#pragma once
#include "tiles.h"
#include <algorithm>
#include <cstring>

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

inline bool changed(const FrameView& src, const FrameView& base, RectI box) noexcept {
    for (int y = box.y; y < box.y + box.height; ++y)
        if (std::memcmp(src.row(y) + box.x * 4, base.row(y) + box.x * 4, box.width * 4))
            return true;
    return false;
}

// Adjacent changed tiles in the same scanline share one JPEG header.
inline int regions(const FrameView& src, const FrameView& base, int tile,
                   RectI* out, int capacity, bool force) noexcept {
    const auto full = [&] { out[0] = {0, 0, src.width, src.height}; return 1; };
    if (force) return full();
    int count = 0, area = 0;
    for (int y = 0; y < src.height; y += tile) {
        bool adjacent = false;
        for (int x = 0; x < src.width; x += tile) {
            RectI box{x, y, std::min(tile, src.width - x), std::min(tile, src.height - y)};
            if (!changed(src, base, box)) {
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
