#include "windows/capture.h"
#include "windows/fit.h"
#include <string>

namespace capture {
class Duplication final : public Reader {
    Graphics gpu;
    ComPtr<IDXGIOutputDuplication> mirror;
    int turns = 0;
    Result status = Lost;

    Result open(HMONITOR selected) {
        ComPtr<IDXGIFactory1> factory;
        auto hr = CreateDXGIFactory1(IID_PPV_ARGS(&factory));
        if (FAILED(hr)) return failure(hr);
        for (UINT i = 0;; ++i) {
            ComPtr<IDXGIAdapter1> adapter;
            hr = factory->EnumAdapters1(i, &adapter);
            if (hr == DXGI_ERROR_NOT_FOUND) return Unsupported;
            if (FAILED(hr)) return failure(hr);
            for (UINT j = 0;; ++j) {
                ComPtr<IDXGIOutput> output;
                if (FAILED(adapter->EnumOutputs(j, &output))) break;
                DXGI_OUTPUT_DESC desc{};
                if (FAILED(output->GetDesc(&desc)) || !desc.AttachedToDesktop ||
                    desc.Monitor != selected) continue;
                if (FAILED(hr = gpu.open(adapter.Get()))) return failure(hr);
                ComPtr<IDXGIOutput1> extended;
                if (FAILED(hr = output.As(&extended))) return failure(hr);
                if (FAILED(hr = extended->DuplicateOutput(gpu.device.Get(), &mirror))) return failure(hr);
                DXGI_OUTDUPL_DESC actual{};
                mirror->GetDesc(&actual);
                const auto rotation = actual.Rotation == DXGI_MODE_ROTATION_UNSPECIFIED ?
                    desc.Rotation : actual.Rotation;
                turns = std::max(0, int(rotation) - int(DXGI_MODE_ROTATION_IDENTITY));
                return Idle;
            }
        }
    }

public:
    explicit Duplication(HMONITOR monitor) : status(open(monitor)) {}
    Result read(uint8_t* pixels, int width, int height) override {
        if (status != Idle) return status;
        ComPtr<IDXGIResource> resource;
        DXGI_OUTDUPL_FRAME_INFO info{};
        const auto hr = mirror->AcquireNextFrame(12, &info, &resource);
        if (hr == DXGI_ERROR_WAIT_TIMEOUT) return Idle;
        if (FAILED(hr)) return failure(hr);
        struct Release {
            IDXGIOutputDuplication* output;
            ~Release() { output->ReleaseFrame(); }
        } release{mirror.Get()};
        ComPtr<ID3D11Texture2D> surface;
        if (FAILED(resource.As(&surface))) return Lost;
        D3D11_TEXTURE2D_DESC desc{};
        surface->GetDesc(&desc);
        return gpu.copy(surface.Get(), int(desc.Width), int(desc.Height), turns, pixels, width, height);
    }
};

class Blit final : public Reader {
    const RECT bounds;
    HDC memory = nullptr;
    HBITMAP bitmap = nullptr;
    HGDIOBJ previous = nullptr;
    void* bits = nullptr;
    int w = 0, h = 0;

    void reset() noexcept {
        if (previous && previous != HGDI_ERROR) SelectObject(memory, previous);
        if (bitmap) DeleteObject(bitmap);
        if (memory) DeleteDC(memory);
        bitmap = nullptr;
        memory = nullptr;
        previous = nullptr;
        bits = nullptr;
    }
public:
    explicit Blit(RECT rect) : bounds(rect) {}
    ~Blit() override { reset(); }
    Result read(uint8_t* pixels, int width, int height) override {
        HDC screen = GetDC(nullptr);
        if (!screen) return Lost;
        struct Release { HDC dc; ~Release() { ReleaseDC(nullptr, dc); } } release{screen};
        if (!bits || w != width || h != height) {
            reset();
            w = width;
            h = height;
            memory = CreateCompatibleDC(screen);
            BITMAPINFO info{};
            info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
            info.bmiHeader.biWidth = w;
            info.bmiHeader.biHeight = -h;
            info.bmiHeader.biPlanes = 1;
            info.bmiHeader.biBitCount = 32;
            bitmap = CreateDIBSection(screen, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
            if (bitmap && memory) previous = SelectObject(memory, bitmap);
            if (!bits || !previous || previous == HGDI_ERROR) { reset(); return Lost; }
            std::memset(bits, 0, size_t(w) * h * 4);
        }
        const int sw = bounds.right - bounds.left, sh = bounds.bottom - bounds.top;
        if (sw < 1 || sh < 1) return Gone;
        const auto box = fit(sw, sh, w, h);
        if (!StretchBlt(memory, box.x, box.y, box.width, box.height,
                        screen, bounds.left, bounds.top, sw, sh, SRCCOPY) || !GdiFlush()) return Lost;
        std::memcpy(pixels, bits, size_t(w) * h * 4);
        for (int i = 3; i < w * h * 4; i += 4) pixels[i] = 255;
        return Frame;
    }
};
} // namespace capture

using namespace capture;

struct Desktop {
    HWND window = nullptr;
    HMONITOR monitor = nullptr;
    DWORD pid = 0;
    int backend = 0;
    std::wstring device;
    RECT bounds{};
    UINT dpi = 0;
    std::unique_ptr<Reader> reader;

    Result read(uint8_t* pixels, int width, int height) {
        if (window) {
            DWORD owner = 0;
            if (!GetWindowThreadProcessId(window, &owner) || owner != pid || !IsWindowVisible(window))
                return Gone;
            if (IsIconic(window)) return Minimized;
            const UINT current = GetDpiForWindow(window);
            if (dpi && current && dpi != current) {
                dpi = current;
                reader.reset();
                return Resized;
            }
            if (current) dpi = current;
        } else {
            MONITORINFOEXW info{};
            info.cbSize = sizeof(info);
            if (!GetMonitorInfoW(monitor, &info) || info.szDevice != device) return Gone;
            const bool change = !EqualRect(&bounds, &info.rcMonitor);
            bounds = info.rcMonitor;
            if (reader && change) {
                reader.reset();
                return Resized;
            }
        }
        if (!reader) {
            switch (backend) {
                case Dxgi: reader = std::make_unique<Duplication>(monitor); break;
                case Gdi: reader = std::make_unique<Blit>(bounds); break;
                case Wgc: reader = create_wgc(window, monitor); break;
                default: return Unsupported;
            }
        }
        return reader->read(pixels, width, height);
    }
};

extern "C" __declspec(dllexport) Desktop* open_source(int backend, void* target, DWORD pid,
                                                       const wchar_t* name) noexcept {
    if (!target || (pid && backend != Wgc) || (!pid && (!name || !*name))) return nullptr;
    try {
        auto d = std::make_unique<Desktop>();
        d->backend = backend;
        d->pid = pid;
        if (pid) d->window = static_cast<HWND>(target);
        else {
            d->monitor = static_cast<HMONITOR>(target);
            d->device = name;
        }
        return d.release();
    } catch (...) { return nullptr; }
}

extern "C" __declspec(dllexport) void close_desktop(Desktop* d) noexcept { delete d; }

static Desktop* primary(int backend) noexcept {
    auto monitor = MonitorFromPoint(POINT{0, 0}, MONITOR_DEFAULTTOPRIMARY);
    MONITORINFOEXW info{};
    info.cbSize = sizeof(info);
    if (!GetMonitorInfoW(monitor, &info)) return nullptr;
    return open_source(backend, monitor, 0, info.szDevice);
}

// Keep the primary-output entry points for earlier managed clients.
extern "C" __declspec(dllexport) Desktop* open_desktop() noexcept { return primary(Dxgi); }

extern "C" __declspec(dllexport) int read_desktop(Desktop* d, uint8_t* dst, int size, int w, int h) noexcept {
    if (!dst || w <= 0 || h <= 0 || w > 8192 || h > 8192 || w * h * 4 > size) return Lost;
    try {
        if (d) return d->read(dst, w, h);
        std::unique_ptr<Desktop> legacy(primary(Gdi));
        return legacy ? legacy->read(dst, w, h) : Lost;
    } catch (...) { return Lost; }
}
