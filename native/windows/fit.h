#pragma once
#include <algorithm>
#include <cstdint>
#include <cstring>

namespace capture {
struct Viewport { int x, y, width, height; };

inline Viewport fit(int sw, int sh, int width, int height) noexcept {
    int w = width, h = height;
    if (int64_t(sw) * height > int64_t(sh) * width)
        h = std::max(1, int(int64_t(width) * sh / sw));
    else
        w = std::max(1, int(int64_t(height) * sw / sh));
    return {(width - w) / 2, (height - h) / 2, w, h};
}

// Duplication returns an unrotated surface. Map output samples back to that surface.
inline bool copy_pixels(const uint8_t* src, int sw, int sh, size_t pitch, int clockwise,
                        uint8_t* dst, int width, int height) noexcept {
    if (!src || !dst || sw < 1 || sh < 1 || sw > 16384 || sh > 16384 ||
        pitch < size_t(sw) * 4 || pitch > UINT32_MAX || width < 1 || height < 1 ||
        width > 8192 || height > 8192 || clockwise < 0 || clockwise > 3) return false;
    const int dw = clockwise % 2 ? sh : sw;
    const int dh = clockwise % 2 ? sw : sh;
    const auto box = fit(dw, dh, width, height);
    if (box.width != width || box.height != height) std::memset(dst, 0, size_t(width) * height * 4);
    for (int j = 0; j < box.height; ++j) {
        const int v = j * dh / box.height;
        auto* out = dst + ((j + box.y) * width + box.x) * 4;
        for (int i = 0; i < box.width; ++i, out += 4) {
            const int u = i * dw / box.width;
            int x = u, y = v;
            switch (clockwise) {
                case 1: x = v; y = sh - 1 - u; break;
                case 2: x = sw - 1 - u; y = sh - 1 - v; break;
                case 3: x = sw - 1 - v; y = u; break;
            }
            std::memcpy(out, src + size_t(y) * pitch + x * 4, 4);
            out[3] = 255;
        }
    }
    return true;
}
}
