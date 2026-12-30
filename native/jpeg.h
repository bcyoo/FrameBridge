#pragma once
#include "tiles.h"

extern "C" {
    FB int jpeg_bound(int width, int height) noexcept;
    FB int encode_bgra(const uint8_t* src, int bytes, int offset, int stride,
                       int width, int height, uint8_t* dst, int capacity) noexcept;
    FB int decode_bgra(const uint8_t* jpeg, int bytes, int offset, int length,
                       uint8_t* dst, int capacity, int start, int stride, int width, int height) noexcept;
}
