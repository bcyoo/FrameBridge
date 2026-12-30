#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <Windows.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <wrl/client.h>
#include <cstring>
#include <algorithm>
using Microsoft::WRL::ComPtr;

// Copy only the primary monitor into a fixed-size, opaque BGRA preview.
class Desktop {
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<IDXGIOutputDuplication> mirror;
    ComPtr<ID3D11Texture2D> staging;
public:
    bool initialize() {
        if (FAILED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0,
            nullptr, 0, D3D11_SDK_VERSION, &device, nullptr, &context))) return false;
        ComPtr<IDXGIDevice> dx;
        ComPtr<IDXGIAdapter> adapter;
        if (FAILED(device.As(&dx)) || FAILED(dx->GetAdapter(&adapter))) return false;
        for (UINT i = 0;; ++i) {
            ComPtr<IDXGIOutput> output;
            if (FAILED(adapter->EnumOutputs(i, &output))) break;
            DXGI_OUTPUT_DESC desc{};
            if (FAILED(output->GetDesc(&desc)) || !desc.AttachedToDesktop ||
                desc.DesktopCoordinates.left || desc.DesktopCoordinates.top ||
                desc.Rotation != DXGI_MODE_ROTATION_IDENTITY) continue;
            ComPtr<IDXGIOutput1> extended;
            return SUCCEEDED(output.As(&extended)) && SUCCEEDED(extended->DuplicateOutput(device.Get(), &mirror));
        }
        return false;
    }

    int acquire(uint8_t* dst, int w, int h) {
        if (!mirror) return -1;
        ComPtr<IDXGIResource> resource;
        DXGI_OUTDUPL_FRAME_INFO info{};
        const auto hr = mirror->AcquireNextFrame(12, &info, &resource);
        if (hr == DXGI_ERROR_WAIT_TIMEOUT) return 0;
        if (FAILED(hr)) return -1;
        struct Release { IDXGIOutputDuplication* p; ~Release() { p->ReleaseFrame(); } } release{mirror.Get()};
        ComPtr<ID3D11Texture2D> surface;
        if (FAILED(resource.As(&surface))) return -1;
        D3D11_TEXTURE2D_DESC desc{};
        surface->GetDesc(&desc);
        if (!staging) {
            desc.Usage = D3D11_USAGE_STAGING;
            desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
            desc.BindFlags = desc.MiscFlags = 0;
            if (FAILED(device->CreateTexture2D(&desc, nullptr, &staging))) return -1;
        }
        context->CopyResource(staging.Get(), surface.Get());
        D3D11_MAPPED_SUBRESOURCE map{};
        if (FAILED(context->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &map))) return -1;
        for (int y=0; y<h; ++y) {
            const auto row = static_cast<const uint8_t*>(map.pData) + size_t(y * desc.Height / h) * map.RowPitch;
            for (int x=0; x<w; ++x) std::memcpy(dst+4*(y*w+x),row+4*(x*desc.Width/w),4);
        }
        context->Unmap(staging.Get(), 0);
        return 1;
    }
};

extern "C" __declspec(dllexport) Desktop* open_desktop() noexcept {
    auto d = new(std::nothrow) Desktop();
    if (d && !d->initialize()) { delete d; return nullptr; }
    return d;
}
extern "C" __declspec(dllexport) void close_desktop(Desktop* d) noexcept { delete d; }
extern "C" __declspec(dllexport) int read_desktop(Desktop* d, uint8_t* dst, int size, int w, int h) noexcept {
    if (!dst || w<=0 || h<=0 || w>8192 || h>8192 || w*h*4>size) return -1;
    if (d) return d->acquire(dst,w,h);
    HDC screen = GetDC(nullptr);
    if (!screen) return -1;
    HDC memory = CreateCompatibleDC(screen);
    BITMAPINFO bi{};
    bi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    bi.bmiHeader.biWidth = w;
    bi.bmiHeader.biHeight = -h;
    bi.bmiHeader.biPlanes = 1;
    bi.bmiHeader.biBitCount = 32;
    void* bits{};
    auto bmp = CreateDIBSection(screen, &bi, DIB_RGB_COLORS, &bits, nullptr, 0);
    auto prev = memory && bmp ? SelectObject(memory, bmp) : nullptr;
    int ok = prev && StretchBlt(memory,0,0,w,h,screen,0,0,
        GetSystemMetrics(SM_CXSCREEN),GetSystemMetrics(SM_CYSCREEN),SRCCOPY);
    if (ok) { GdiFlush(); std::memcpy(dst,bits,w*h*4); }
    if (prev) SelectObject(memory,prev);
    if (bmp) DeleteObject(bmp);
    if (memory) DeleteDC(memory);
    ReleaseDC(nullptr,screen);
    return ok ? 1 : -1;
}
