#include "tiles.h"
#include <array>
#include <thread>
#include <memory>
#include <iostream>
#include <stdexcept>
#include <vector>

static void require(bool ok) { if (!ok) throw std::runtime_error("frame invariant"); }

int main() {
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
