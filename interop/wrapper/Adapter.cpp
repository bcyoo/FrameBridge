#include "Adapter.h"
#include "../../native/tiles.h"

void* allocate_history(int width,int height) noexcept {
    return start_history(width,height);
}

void discard_history(void* state) noexcept {
    auto* s=static_cast<History*>(state);
    stop_history(s);
    destroy_history(s);
}

int count_regions(void* state,unsigned char* pixels,int length,int stride) noexcept {
    RectI rects[64];
    return compare_frame(static_cast<History*>(state),pixels,length,stride,32,rects,64,false);
}
