#include "tiles.h"
#include <algorithm>
#include <cstring>
#include <mutex>
#include <vector>

struct History {
    std::mutex gate;
    const int w, h;
    bool stopped = false;
    std::vector<uint8_t> previous;
    History(int width, int height) : w(width), h(height) {}
};

History* start_history(int w, int h) noexcept {
    if (w < 1 || h < 1 || w > 8192 || h > 8192) return nullptr;
    try { return new History(w, h); } catch (...) { return nullptr; }
}

int compare_frame(History* s, const uint8_t* src, int bytes, int stride, int tile,
                  RectI* patches, int cap, bool force) noexcept {
    if (!s || !src || !patches || cap < 1 || tile < 4 || tile > 512 ||
        stride < s->w * 4 || int64_t(stride) * (s->h - 1) + s->w * 4 > bytes) return -1;
    try {
        std::scoped_lock lock(s->gate);
        if (s->stopped) return -2;
        const int row = s->w * 4;
        int count = 0, area = 0;
        bool full = force || s->previous.empty();
        // Coalesce horizontal runs without ever reading the tail padding.
        for (int y = 0; !full && y < s->h; y += tile) {
            const int h = std::min(tile, s->h - y);
            bool active = false;
            for (int x = 0; x < s->w; x += tile) {
                const int w = std::min(tile, s->w - x);
                bool different = false;
                for (int dy = y; dy < y + h && !different; ++dy)
                    different = std::memcmp(src + dy * stride + x * 4,
                        s->previous.data() + dy * row + x * 4, w * 4) != 0;
                if (different) {
                    area += w * h;
                    if (area * 10 >= s->w * s->h * 6 || (!active && count == cap)) {
                        full = true;
                        break;
                    }
                    if (active) patches[count - 1].width += w;
                    else patches[count++] = {x, y, w, h};
                }
                active = different;
            }
        }
        if (full) {
            patches[0] = {0, 0, s->w, s->h};
            count = 1;
        }
        if (count) {
            s->previous.resize(row * s->h);
            for (int y = 0; y < s->h; ++y)
                std::memcpy(s->previous.data() + y * row, src + y * stride, row);
        }
        return count;
    } catch (...) { return -3; }
}

void stop_history(History* s) noexcept {
    if (!s) return;
    std::scoped_lock lock(s->gate);
    s->stopped = true;
    std::vector<uint8_t>().swap(s->previous);
}

void destroy_history(History* s) noexcept { delete s; }
