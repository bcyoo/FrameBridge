#pragma once
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <wrl/client.h>
#include <cstdint>
#include <memory>

namespace capture {
using Microsoft::WRL::ComPtr;
enum Result : int { Unsupported = -4, Denied = -3, Gone = -2, Lost = -1,
                    Idle = 0, Frame = 1, Minimized = 2, Resized = 3 };
enum Backend : int { Dxgi = 1, Wgc = 2, Gdi = 3 };

inline Result failure(HRESULT hr) noexcept {
    if (hr == E_ACCESSDENIED || hr == DXGI_ERROR_ACCESS_DENIED) return Denied;
    if (hr == E_NOTIMPL || hr == DXGI_ERROR_UNSUPPORTED || hr == REGDB_E_CLASSNOTREG) return Unsupported;
    return Lost;
}

struct Reader {
    virtual ~Reader() = default;
    virtual Result read(uint8_t* pixels, int width, int height) = 0;
};

class Graphics {
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<ID3D11Texture2D> staging;
public:
    ComPtr<ID3D11Device> device;
    HRESULT open(IDXGIAdapter* adapter);
    Result copy(ID3D11Texture2D* texture, int sw, int sh, int turns,
                uint8_t* pixels, int width, int height);
};

std::unique_ptr<Reader> create_wgc(HWND window, HMONITOR monitor);
}
