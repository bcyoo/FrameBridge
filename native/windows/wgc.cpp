#include "capture.h"
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <atomic>

namespace capture {
namespace wc = winrt::Windows::Graphics::Capture;
namespace d3d = winrt::Windows::Graphics::DirectX::Direct3D11;
using SurfaceAccess = ::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess;
using winrt::check_hresult;
constexpr auto format = winrt::Windows::Graphics::DirectX::DirectXPixelFormat::B8G8R8A8UIntNormalized;

class WgcReader final : public Reader {
    Graphics gpu;
    d3d::IDirect3DDevice direct{nullptr};
    wc::GraphicsCaptureItem item{nullptr};
    wc::Direct3D11CaptureFramePool pool{nullptr};
    wc::GraphicsCaptureSession session{nullptr};
    winrt::Windows::Graphics::SizeInt32 size{};
    const std::shared_ptr<std::atomic_bool> closed = std::make_shared<std::atomic_bool>(false);
    wc::GraphicsCaptureItem::Closed_revoker revoked;
    Result status = Lost;

    void start(HWND window, HMONITOR monitor) {
        if (!wc::GraphicsCaptureSession::IsSupported()) { status = Unsupported; return; }
        auto factory = winrt::get_activation_factory<wc::GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
        const auto iid = winrt::guid_of<wc::GraphicsCaptureItem>();
        if (window) check_hresult(factory->CreateForWindow(window, iid, winrt::put_abi(item)));
        else check_hresult(factory->CreateForMonitor(monitor, iid, winrt::put_abi(item)));
        revoked = item.Closed(winrt::auto_revoke, [flag = closed](auto const&, auto const&) noexcept {
            flag->store(true);
        });
        size = item.Size();
        if (size.Width <= 0 || size.Height <= 0) { status = Gone; return; }
        check_hresult(gpu.open(nullptr));
        ComPtr<IDXGIDevice> dxgi;
        check_hresult(gpu.device.As(&dxgi));
        winrt::com_ptr<IInspectable> inspectable;
        check_hresult(CreateDirect3D11DeviceFromDXGIDevice(dxgi.Get(), inspectable.put()));
        direct = inspectable.as<d3d::IDirect3DDevice>();
        pool = wc::Direct3D11CaptureFramePool::CreateFreeThreaded(direct, format, 2, size);
        session = pool.CreateCaptureSession(item);
        session.StartCapture();
        status = Idle;
    }
public:
    WgcReader(HWND window, HMONITOR monitor) {
        try { start(window, monitor); }
        catch (const winrt::hresult_error& e) { status = failure(e.code()); }
    }

    ~WgcReader() override {
        revoked.revoke();
        try { if (session) session.Close(); } catch (...) {}
        try { if (pool) pool.Close(); } catch (...) {}
        try { if (direct) direct.Close(); } catch (...) {}
    }

    Result read(uint8_t* pixels, int width, int height) override {
        if (closed->load()) return Gone;
        if (status != Idle) return status;
        try {
            if (FAILED(gpu.device->GetDeviceRemovedReason())) return Lost;
            auto frame = pool.TryGetNextFrame();
            if (!frame) return Idle;
            if (auto newer = pool.TryGetNextFrame()) {
                frame.Close();
                frame = std::move(newer);
            }
            const auto content = frame.ContentSize();
            if (content.Width <= 0 || content.Height <= 0) {
                frame.Close();
                return Minimized;
            }
            if (content.Width != size.Width || content.Height != size.Height) {
                frame.Close();
                pool.Recreate(direct, format, 2, content);
                size = content;
                return Resized;
            }
            Result result;
            {
                auto access = frame.Surface().as<SurfaceAccess>();
                ComPtr<ID3D11Texture2D> texture;
                check_hresult(access->GetInterface(IID_PPV_ARGS(&texture)));
                result = gpu.copy(texture.Get(), content.Width, content.Height, 0, pixels, width, height);
            }
            frame.Close();
            return closed->load() ? Gone : result;
        } catch (const winrt::hresult_error& e) { return failure(e.code()); }
    }
};

std::unique_ptr<Reader> create_wgc(HWND window, HMONITOR monitor) {
    return std::make_unique<WgcReader>(window, monitor);
}
}
