#include "jpeg.h"
#include "regions.h"
#include <turbojpeg.h>
#include <memory>

namespace {
using Codec = std::unique_ptr<void, decltype(&tj3Destroy)>;
constexpr int sampling = TJSAMP_420;
}

int jpeg_bound(int w, int h) noexcept {
    if (w < 1 || h < 1 || w > 8192 || h > 8192) return -1;
    const size_t len = tj3JPEGBufSize(w, h, sampling);
    return len && len <= INT32_MAX ? static_cast<int>(len) : -1;
}

int encode_bgra(const uint8_t* src, int bytes, int offset, int stride,
                int w, int h, uint8_t* dst, int capacity) noexcept {
    const int bound = jpeg_bound(w, h);
    if (!src || !dst || offset < 0 || offset >= bytes || bound < 0 || capacity < bound ||
        !fb::FrameView{src + offset, w, h, stride}.fits(bytes - offset)) return -1;
    Codec codec(tj3Init(TJINIT_COMPRESS), tj3Destroy);
    if (!codec || tj3Set(codec.get(), TJPARAM_NOREALLOC, 1) ||
        tj3Set(codec.get(), TJPARAM_SUBSAMP, sampling) || tj3Set(codec.get(), TJPARAM_QUALITY, 82))
        return -2;
    size_t size = capacity;
    if (tj3Compress8(codec.get(), src + offset, w, stride, h, TJPF_BGRA, &dst, &size) ||
        size > static_cast<size_t>(capacity)) return -3;
    return static_cast<int>(size);
}

int decode_bgra(const uint8_t* jpeg, int bytes, int offset, int length,
                uint8_t* dst, int capacity, int start, int stride, int w, int h) noexcept {
    if (!jpeg || !dst || offset < 0 || length < 4 || length > bytes || offset > bytes - length ||
        start < 0 || start >= capacity || !fb::FrameView{dst + start, w, h, stride}.fits(capacity - start))
        return -1;
    const auto* src = jpeg + offset;
    if (src[0] != 0xff || src[1] != 0xd8 || src[length - 2] != 0xff || src[length - 1] != 0xd9)
        return -1;
    // Isolate tables between tiles. Validate dimensions before writing a single output pixel.
    Codec codec(tj3Init(TJINIT_DECOMPRESS), tj3Destroy);
    if (!codec || tj3Set(codec.get(), TJPARAM_STOPONWARNING, 1) ||
        tj3Set(codec.get(), TJPARAM_MAXMEMORY, 32) ||
        tj3Set(codec.get(), TJPARAM_MAXPIXELS, w * h) || tj3Set(codec.get(), TJPARAM_SCANLIMIT, 32) ||
        tj3DecompressHeader(codec.get(), src, length) ||
        tj3Get(codec.get(), TJPARAM_JPEGWIDTH) != w || tj3Get(codec.get(), TJPARAM_JPEGHEIGHT) != h ||
        tj3Get(codec.get(), TJPARAM_PRECISION) != 8) return -2;
    return tj3Decompress8(codec.get(), src, length, dst + start, stride, TJPF_BGRA) ? -3 : 0;
}
