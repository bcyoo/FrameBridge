#pragma once
#include "history.h"
#include "jpeg.h"
#include <algorithm>
#include <array>
#include <cstring>

namespace fb::mobile {
constexpr int maxWidth = 1280, maxHeight = 720, bytes = maxWidth * maxHeight * 4;
constexpr int limit = 4 * 1024 * 1024 + 4;

// Scale to the negotiated canvas. A portrait source must not be stretched into landscape.
inline void fit(const uint8_t* src, int w, int h, uint8_t* dst, int width, int height, bool fast) noexcept {
    const int pitch = width*4;
    int dw = width, dh = height;
    if (w * height > h * width) dh = std::max(1, h * width / w);
    else dw = std::max(1, w * height / h);
    const int top = (height-dh)/2, left = (width-dw)/2;
    std::array<int, maxWidth> offsets;
    if (fast) {
        for (int x=0; x<dw; ++x) offsets[x] = (x*w/dw)*4;
        std::memset(dst, 0, top*pitch);
        std::memset(dst+(top+dh)*pitch, 0, (height-top-dh)*pitch);
    } else std::memset(dst, 0, pitch*height);
    for (int y=0; y<dh; ++y) {
        const auto* row = src + (y*h/dh)*w*4;
        auto* line = dst + (top+y)*pitch;
        auto* out = line + left*4;
        if (fast) {
            std::memset(line,0,left*4);
            std::memset(out+dw*4,0,(width-left-dw)*4);
        }
        for (int x=0; x<dw; ++x) {
            const auto* p = row + (fast ? offsets[x] : (x*w/dw)*4);
            out[x*4] = p[2];
            out[x*4+1] = p[1];
            out[x*4+2] = p[0];
            out[x*4+3] = 255;
        }
    }
}

inline void put(uint8_t* data, int pos, int n) noexcept {
    for (int i=0; i<4; ++i) data[pos+i] = uint8_t(uint32_t(n) >> (i*8));
}

// The caller must finish the returned ticket even if the socket disappears during the write.
inline int prepare(History* history, const uint8_t* rgba, int w, int h, uint8_t* scratch,
                   uint8_t* packet, int seq, int base, uint64_t& ticket, bool fast) noexcept {
    if (!history) return -1;
    const int width = history->width, height = history->height, pitch = width*4;
    if (!((width == 768 && height == 432) || (width == maxWidth && height == maxHeight)) || !rgba ||
        !scratch || !packet || w <= 0 || w > 1280 || h <= 0 || h > 1280 ||
        seq <= 0 || base < 0 || (base && base != seq-1)) return -1;
    fit(rgba, w, h, scratch, width, height, fast);
    std::array<RectI,64> boxes{};
    int count = prepare_frame_mode(history, scratch, pitch*height, pitch, 32, boxes.data(), 64, base == 0, &ticket, fast);
    if (count < 0) return count;
    if (count == 1 && boxes[0].width == width && boxes[0].height == height) base = 0;
    put(packet, 4, seq);
    put(packet, 8, base);
    put(packet, 12, count);
    int pos = 16;
    for (int i=0; i<count; ++i) {
        const auto& r = boxes[i];
        if (pos > limit-20) return -1;
        const int length = encode_bgra(scratch, pitch*height, r.y*pitch + r.x*4, pitch,
            r.width, r.height, packet+pos+20, limit-pos-20);
        if (length <= 0 || length > limit-pos-20) return -1;
        put(packet, pos, r.x);
        put(packet, pos+4, r.y);
        put(packet, pos+8, r.width);
        put(packet, pos+12, r.height);
        put(packet, pos+16, length);
        pos += 20 + length;
    }
    put(packet, 0, pos-4);
    return pos;
}
}
