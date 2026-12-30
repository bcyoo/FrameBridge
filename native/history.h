#pragma once
#include "tiles.h"
#include <memory>
#include <mutex>

struct History {
    using Pixels = std::unique_ptr<uint8_t[]>;
    using Allocate = Pixels (*)(size_t);

    const int width, height;
    std::mutex gate;
    Pixels committed, candidate;
    uint64_t serial = 0, pending = 0;
    bool ready = false, changed = false, stopped = false;

    static History* create(int w, int h, Allocate allocate) noexcept {
        // Two surfaces together may occupy at most 128 MiB. Validate before multiplication.
        if (w < 1 || h < 1 || w > 8192 || h > 8192 || w * h > 16 * 1024 * 1024) return nullptr;
        try {
            const size_t size = size_t(w) * h * 4;
            auto base = allocate(size);
            if (!base) return nullptr;
            auto next = allocate(size);
            if (!next) return nullptr;
            return new History(w, h, std::move(base), std::move(next));
        } catch (...) { return nullptr; }
    }

    void finish(bool accepted) noexcept {
        if (accepted && changed) {
            committed.swap(candidate);
            ready = true;
        }
        pending = 0;
    }

private:
    History(int w, int h, Pixels base, Pixels next) :
        width(w), height(h), committed(std::move(base)), candidate(std::move(next)) {}
};
