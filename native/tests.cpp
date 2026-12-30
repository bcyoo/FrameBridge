#include "tiles.h"
#include "windows/fit.h"
#include "jpeg.h"
#include "history.h"
#include "mobile.h"
#include "regions.h"
#include <algorithm>
#include <array>
#include <thread>
#include <memory>
#include <iostream>
#include <stdexcept>
#include <vector>

static void require(bool ok) { if (!ok) throw std::runtime_error("frame invariant"); }

static void parity() {
    for (const auto [w,h] : {std::pair{1280,720}, {768,432}, {103,53}}) {
        const int stride = 4*w+7;
        std::vector<uint8_t> a(stride*h, 1), b(a);
        for (int n=0; n<72; ++n) {
            if (n == 1) a[stride*(h-1) + 4*w - 1] ^= 1;
            if (n > 1) a[((n*37)%h)*stride+(n*89)%(w*4)] ^= 1;
            a[n%h*stride+w*4] ^= 1; // padding must not participate
            RectI plain[64]{}, fast[64]{};
            const fb::FrameView x{a.data(),w,h,stride}, y{b.data(),w,h,stride};
            const int count = fb::regions(x,y,32,plain,64,false,false);
            require(count == fb::regions(x,y,32,fast,64,false,true));
            require(std::memcmp(plain,fast,count*sizeof(RectI)) == 0);
        }
    }
    std::vector<uint8_t> src(1280*1280*4), a(fb::mobile::bytes), b(a.size(), 77);
    for (size_t i=0; i<src.size(); ++i) src[i] = uint8_t(i*29 + i/7);
    for (const auto [w,h] : {std::pair{1280,800}, {800,1280}, {1280,720}, {721,399}, {1,46}}) {
        fb::mobile::fit(src.data(),w,h,a.data(),1280,720,false);
        fb::mobile::fit(src.data(),w,h,b.data(),1280,720,true);
        require(a==b);
    }
    std::cout << "PASS  tile scan and aspect fit parity\n";
}

static void transactions() {
    require(History::create(4, 4, [](size_t) { return History::Pixels{}; }) == nullptr);
    require(History::create(4, 4, [](size_t bytes) {
        static int calls = 0;
        if (++calls == 2) throw std::bad_alloc{};
        return std::make_unique<uint8_t[]>(bytes);
    }) == nullptr);
    using Handle = std::unique_ptr<History, decltype(&destroy_history)>;
    require(!start_history(-1, 64) && !start_history(8192, 8192));
    Handle engine(start_history(160, 32), destroy_history);
    require(engine != nullptr);
    std::vector<uint8_t> frame(160 * 32 * 4);
    RectI boxes[4]{};
    auto prepare = [&](uint64_t& id, int cap = 4) {
        return prepare_frame(engine.get(), frame.data(), int(frame.size()), 640, 32, boxes, cap, false, &id);
    };
    uint64_t first, next;
    require(prepare(first) == 1 && boxes[0].width == 160);
    frame[0] = 1; // Input lifetime ends at return. The candidate must not change.
    require(prepare(next) == -4 && next == 0);
    require(finish_frame(engine.get(), first, true) == 0);
    require(prepare(next) == 1 && boxes[0].width == 32);
    require(finish_frame(engine.get(), first, true) == -4);
    require(finish_frame(engine.get(), next, false) == 0);
    frame[32 * 4] = 1;
    require(prepare(next) == 1 && boxes[0].x == 0 && boxes[0].width == 64);
    require(finish_frame(engine.get(), next, false) == 0);
    frame[32 * 4] = 0;
    frame[128 * 4] = 1;
    require(prepare(next, 1) == 1 && boxes[0].width == 160); // Rectangle budget.
    require(finish_frame(engine.get(), next, false) == 0);
    frame[64 * 4] = 1;
    require(prepare(next) == 1 && boxes[0].width == 160); // Exactly 60%.
    stop_history(engine.get());
    require(finish_frame(engine.get(), next, true) == -2);
    std::cout << "PASS  owned snapshot, discarded candidate, stale ticket, bounds and 60% switch\n";
}

static void codec() {
    constexpr int w=17, h=13, pitch=80, start=4;
    std::vector<uint8_t> data(start + (h - 1) * pitch + w * 4, 81);
    std::vector<uint8_t> compressed(jpeg_bound(w,h));
    const int capacity = int(compressed.size()), bytes = int(data.size());
    auto encode = [&](int limit) {
        return encode_bgra(data.data(), bytes, start, pitch, w, h, compressed.data(), limit);
    };
    require(encode(capacity - 1) < 0);
    const int size = encode(capacity);
    require(size > 0);
    std::fill(data.begin(), data.end(), 0);
    auto decode = [&](int len, int width) {
        return decode_bgra(compressed.data(), capacity, 0, len, data.data(), bytes, start, pitch, width, h);
    };
    require(decode(size - 1, w) < 0 && decode(size, w - 1) < 0);
    require(decode(size, w) == 0 && data[0] == 0 && data[start + 4*w] == 0);
    require(data[start] == 81 && data[bytes - 4] == 81 && data.back() == 255);
    std::cout << "PASS  padded JPEG, exact last row, truncated data and geometry\n";
}

static void orientation() {
    // Two rows of three pixels, with a fourth padding pixel which must never be sampled.
    uint8_t input[32]{};
    for (int y = 0; y < 2; ++y)
        for (int x = 0; x < 3; ++x) input[y * 16 + x * 4] = uint8_t(1 + y * 3 + x);
    const int expected[][6] = {{1,2,3,4,5,6}, {4,1,5,2,6,3}, {6,5,4,3,2,1}, {3,6,2,5,1,4}};
    uint8_t output[36]{};
    for (int turn = 0; turn < 4; ++turn) {
        require(capture::copy_pixels(input, 3, 2, 16, turn, output, turn % 2 ? 2 : 3, turn % 2 ? 3 : 2));
        for (int i = 0; i < 6; ++i) require(output[i * 4] == expected[turn][i]);
    }
    require(!capture::copy_pixels(input, 3, 2, 11, 0, output, 3, 2));
    const auto fit = capture::fit(1920, 1200, 768, 432);
    require(fit.x == 38 && fit.y == 0 && fit.width == 691 && fit.height == 432);
    require(capture::copy_pixels(input, 3, 2, 16, 0, output, 3, 3));
    require(output[0] == 1 && output[24] == 0);
    std::cout << "PASS  four rotations, padded row pitch and aspect ratio\n";
}

int main() {
    orientation();
    parity();
    transactions();
    codec();
    constexpr int w = 103, h = 53, stride = 432;
    std::vector<uint8_t> data(stride * h);
    for (int pass = 0; pass < 1000; ++pass) {
        std::unique_ptr<History, decltype(&destroy_history)> cache(start_history(w,h), destroy_history);
        std::array<RectI, 32> r{};
        auto scan = [&] { return compare_frame(cache.get(), data.data(), int(data.size()), stride, 16, r.data(), int(r.size()), false); };
        require(scan() == 1 && r[0].width == w);
        data[w * 4] ^= 1;
        require(scan() == 0);
        data[stride * (h - 1) + (w - 1) * 4] ^= 1;
        require(scan() == 1 && r[0].width == 7 && r[0].height == 5);
        require(compare_frame(cache.get(), data.data(), 10, stride, 16, r.data(), 1, false) == -1);
        std::thread reader([&] { int n = scan(); require(n == 0 || n == -2); });
        stop_history(cache.get());
        reader.join();
        stop_history(cache.get());
        require(scan() == -2);
    }
    std::cout << "1000 cycles: padding, edge tile, bounds and concurrent stop passed\n";
}
