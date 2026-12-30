#pragma once
#include "tiles.h"
#include <algorithm>
#include <cstring>
#if defined(__aarch64__)
#include <arm_neon.h>
#elif defined(_M_X64) || defined(__SSE2__)
#include <emmintrin.h>
#endif

namespace fb {
struct FrameView {
    const uint8_t* pixels;
    int width, height, stride;

    const uint8_t* row(int y) const noexcept { return pixels + size_t(y) * stride; }
    bool fits(int bytes) const noexcept {
        return pixels && width > 0 && height > 0 && width <= 8192 && height <= 8192 &&
            stride >= width * 4 && int64_t(stride) * (height - 1) + width * 4 <= bytes;
    }
};

// Exactly 32 pixels. Never vector-load past a shortened last tile.
inline bool different32(const uint8_t* a, const uint8_t* b) noexcept {
#if defined(__aarch64__)
    uint8x16_t diff = vdupq_n_u8(0);
    for (int i=0; i<128; i+=16)
        diff = vorrq_u8(diff, veorq_u8(vld1q_u8(a+i), vld1q_u8(b+i)));
    return vmaxvq_u8(diff) != 0;
#elif defined(_M_X64) || defined(__SSE2__)
    auto diff = _mm_setzero_si128();
    for (int i=0; i<128; i+=16)
        diff = _mm_or_si128(diff, _mm_xor_si128(_mm_loadu_si128(reinterpret_cast<const __m128i*>(a+i)),
                                                _mm_loadu_si128(reinterpret_cast<const __m128i*>(b+i))));
    return _mm_movemask_epi8(_mm_cmpeq_epi8(diff, _mm_setzero_si128())) != 0xffff;
#else
    return std::memcmp(a,b,128) != 0;
#endif
}

inline bool changed(const FrameView& src, const FrameView& base, RectI box, bool fast = true) noexcept {
    for (int y = box.y; y < box.y + box.height; ++y) {
        const auto* a = src.row(y) + box.x * 4;
        const auto* b = base.row(y) + box.x * 4;
        if (fast && box.width == 32 ? different32(a,b) : std::memcmp(a,b,box.width*4) != 0) return true;
    }
    return false;
}

// Adjacent changed tiles in the same scanline share one JPEG header.
inline int regions(const FrameView& src, const FrameView& base, int tile,
                   RectI* out, int capacity, bool force, bool fast = true) noexcept {
    const auto full = [&] { out[0] = {0, 0, src.width, src.height}; return 1; };
    if (force) return full();
    int count = 0, area = 0;
    for (int y = 0; y < src.height; y += tile) {
        bool adjacent = false;
        for (int x = 0; x < src.width; x += tile) {
            RectI box{x, y, std::min(tile, src.width - x), std::min(tile, src.height - y)};
            if (!changed(src, base, box, fast)) {
                adjacent = false;
                continue;
            }
            area += box.width * box.height;
            if (area * 10 >= src.width * src.height * 6 || (!adjacent && count == capacity))
                return full();
            if (adjacent) out[count - 1].width += box.width;
            else out[count++] = box;
            adjacent = true;
        }
    }
    return count;
}
} // namespace fb
