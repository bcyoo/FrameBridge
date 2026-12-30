#include "regions.h"
#include "history.h"

History* start_history(int w, int h) noexcept {
    // The first accepted frame is always a complete copy.
    return History::create(w, h, [](size_t size) { return History::Pixels(new uint8_t[size]); });
}

static int scan(History* s, const uint8_t* src, int bytes, int stride, int tile,
                RectI* boxes, int cap, bool force, uint64_t* ticket, bool fast = true) noexcept {
    if (!s || !boxes || cap < 1 || tile < 4 || tile > 512) return -1;
    const fb::FrameView input{src, s->width, s->height, stride};
    if (!input.fits(bytes)) return -1;
    try {
        std::scoped_lock lock(s->gate);
        if (s->stopped) return -2;
        if (s->pending) return -4;
        const int row = 4 * s->width;
        const fb::FrameView base{s->committed.get(), s->width, s->height, row};
        const int n = fb::regions(input, base, tile, boxes, cap, force || !s->ready, fast);
        if (n > 0) {
            if (fast && row == stride) std::memcpy(s->candidate.get(), src, size_t(row) * s->height);
            else for (int y = 0; y < s->height; ++y)
                std::memcpy(s->candidate.get() + size_t(y) * row, input.row(y), row);
        }
        s->changed = n > 0;
        if (ticket) {
            if (++s->serial == 0) ++s->serial;
            *ticket = s->pending = s->serial;
        } else {
            s->finish(true); // Local comparisons have no downstream delivery step.
        }
        return n;
    } catch (...) { return -3; }
}

int prepare_frame(History* s, const uint8_t* src, int bytes, int stride, int tile,
                  RectI* boxes, int cap, bool force, uint64_t* ticket) noexcept {
    return prepare_frame_mode(s, src, bytes, stride, tile, boxes, cap, force, ticket, true);
}

int prepare_frame_mode(History* s, const uint8_t* src, int bytes, int stride, int tile,
                       RectI* boxes, int cap, bool force, uint64_t* ticket, bool fast) noexcept {
    if (!ticket) return -1;
    *ticket = 0;
    return scan(s, src, bytes, stride, tile, boxes, cap, force, ticket, fast);
}

int finish_frame(History* s, uint64_t ticket, bool accepted) noexcept {
    if (!s || !ticket) return -1;
    try {
        std::scoped_lock lock(s->gate);
        if (s->stopped) return -2;
        if (s->pending != ticket) return -4;
        s->finish(accepted);
        return 0;
    } catch (...) { return -3; }
}

int compare_frame(History* s, const uint8_t* src, int bytes, int stride, int tile,
                  RectI* boxes, int cap, bool force) noexcept {
    return scan(s, src, bytes, stride, tile, boxes, cap, force, nullptr);
}

void stop_history(History* s) noexcept {
    if (!s) return;
    std::scoped_lock lock(s->gate);
    s->stopped = true;
    s->finish(false);
    s->committed.reset();
    s->candidate.reset();
}

void destroy_history(History* s) noexcept { delete s; }
