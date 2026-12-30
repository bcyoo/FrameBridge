#include "capture.h"
#include "fit.h"

namespace capture {
HRESULT Graphics::open(IDXGIAdapter* adapter) {
    return D3D11CreateDevice(adapter, adapter ? D3D_DRIVER_TYPE_UNKNOWN : D3D_DRIVER_TYPE_HARDWARE,
        nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION,
        device.ReleaseAndGetAddressOf(), nullptr, context.ReleaseAndGetAddressOf());
}

Result Graphics::copy(ID3D11Texture2D* texture, int sw, int sh, int turns,
                      uint8_t* pixels, int width, int height) {
    D3D11_TEXTURE2D_DESC desc{};
    texture->GetDesc(&desc);
    if (desc.Format != DXGI_FORMAT_B8G8R8A8_UNORM || desc.SampleDesc.Count != 1 ||
        sw <= 0 || sh <= 0 || UINT(sw) > desc.Width || UINT(sh) > desc.Height) return Lost;
    D3D11_TEXTURE2D_DESC current{};
    if (staging) staging->GetDesc(&current);
    if (current.Width != desc.Width || current.Height != desc.Height || current.Format != desc.Format) {
        desc.Usage = D3D11_USAGE_STAGING;
        desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        desc.BindFlags = desc.MiscFlags = 0;
        auto hr = device->CreateTexture2D(&desc, nullptr, staging.ReleaseAndGetAddressOf());
        if (FAILED(hr)) return failure(hr);
    }
    context->CopyResource(staging.Get(), texture);
    D3D11_MAPPED_SUBRESOURCE map{};
    const auto hr = context->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &map);
    if (FAILED(hr)) return failure(hr);
    const bool ok = copy_pixels(static_cast<const uint8_t*>(map.pData), sw, sh, map.RowPitch,
                                turns, pixels, width, height);
    context->Unmap(staging.Get(), 0);
    return ok ? Frame : Lost;
}
}
