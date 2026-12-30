#pragma once
#include <cstdint>
#if defined(_WIN32) && defined(framecore_EXPORTS)
#define FB __declspec(dllexport)
#elif defined(_WIN32)
#define FB __declspec(dllimport)
#else
#define FB __attribute__((visibility("default")))
#endif

struct RectI { int x, y, width, height; };
struct History;
extern "C" {
    FB History* start_history(int width, int height) noexcept;
    // The byte count includes any row padding. Source is borrowed for this call only.
    // Negative return values are errors. A full frame fits into one output slot.
    FB int compare_frame(History*, const uint8_t*, int bytes, int stride, int tile,
                         RectI*, int capacity, bool force_full) noexcept;
    FB void stop_history(History*) noexcept;
    // Destroy only after all calls have returned. SafeHandle enforces this on .NET.
    FB void destroy_history(History*) noexcept;
}
