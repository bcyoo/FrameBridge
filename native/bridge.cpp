#include <jni.h>
#include "history.h"
#include "jpeg.h"
#include "mobile.h"
#include <array>
#include <cstring>

namespace {
uint8_t* direct(JNIEnv* env, jobject bytes, jint offset, jint remaining) noexcept {
    if (!bytes || offset < 0 || remaining <= 0 ||
        jlong(offset) + remaining > env->GetDirectBufferCapacity(bytes)) return nullptr;
    auto* p = static_cast<uint8_t*>(env->GetDirectBufferAddress(bytes));
    return p ? p + offset : nullptr;
}

jint scan(JNIEnv* env, History* state, const uint8_t* pixels, jint size,
          jint stride, jintArray output) noexcept {
    if (!pixels || !output || env->GetArrayLength(output) < 256) return -1;
    std::array<RectI,64> patches{};
    const int n = compare_frame(state, pixels, size, stride, 32, patches.data(), 64, false);
    if (n <= 0) return n;
    std::array<jint,256> result{};
    for (int i = 0; i < n; ++i) {
        const auto& r = patches[i];
        result[i*4] = r.x;
        result[i*4+1] = r.y;
        result[i*4+2] = r.width;
        result[i*4+3] = r.height;
    }
    env->SetIntArrayRegion(output, 0, 4*n, result.data());
    return n;
}
}

extern "C" JNIEXPORT jlong JNICALL Java_lab_frame_NativeFrameBridge_create(JNIEnv*,jclass,jint w,jint h) {
    return reinterpret_cast<jlong>(start_history(w,h));
}

extern "C" JNIEXPORT jint JNICALL Java_lab_frame_NativeFrameBridge_regions(
    JNIEnv* env,jclass,jlong state,jobject bytes,jint offset,jint remaining,jint stride,jintArray output) {
    return scan(env, reinterpret_cast<History*>(state), direct(env, bytes, offset, remaining),
                remaining, stride, output);
}

extern "C" JNIEXPORT jint JNICALL Java_lab_frame_NativeFrameBridge_rgba(
    JNIEnv* env, jclass, jlong handle, jobject bytes, jint offset, jint remaining,
    jint rowStride, jint pixelStride, jobject packed, jint start, jint capacity, jintArray boxes) {
    auto* state = reinterpret_cast<History*>(handle);
    const auto* src = direct(env, bytes, offset, remaining);
    auto* dst = direct(env, packed, start, capacity);
    if (!state || !src || !dst || pixelStride < 4 || !boxes || env->GetArrayLength(boxes) < 256)
        return -1;

    const int w = state->width, h = state->height; // Bounded by History::create.
    const int row = w * 4;
    const int64_t visible = int64_t(w - 1) * pixelStride + 4;
    const int64_t required = int64_t(h - 1) * rowStride + visible;
    if (rowStride < visible || required > remaining || capacity < row * h) return -1;
    // Direct buffer slices may alias even when their Java objects differ.
    const auto a = reinterpret_cast<uintptr_t>(src), b = reinterpret_cast<uintptr_t>(dst);
    if (a <= b ? b - a < uintptr_t(required) : a - b < uintptr_t(row * h)) return -1;

    if (pixelStride == 4 && rowStride == row) {
        std::memcpy(dst, src, size_t(row) * h);
    } else {
        for (int y = 0; y < h; ++y) {
            const auto* from = src + size_t(y) * rowStride;
            auto* to = dst + size_t(y) * row;
            if (pixelStride == 4) std::memcpy(to, from, row);
            else for (int x = 0; x < w; ++x)
                std::memcpy(to + x * 4, from + size_t(x) * pixelStride, 4);
        }
    }
    return scan(env, state, dst, row * h, row, boxes);
}

extern "C" JNIEXPORT void JNICALL Java_lab_frame_NativeFrameBridge_release(JNIEnv*,jclass,jlong handle) {
    auto* state=reinterpret_cast<History*>(handle);
    stop_history(state);
    destroy_history(state);
}

extern "C" JNIEXPORT jint JNICALL Java_lab_frame_NativeFrameBridge_encode(
        JNIEnv* env, jclass, jlong handle, jobject rgba, jint w, jint h, jobject scratch,
        jobject packet, jint seq, jint base, jlongArray result, jboolean fast) {
    if (w <= 0 || w > 1280 || h <= 0 || h > 1280 || !result || env->GetArrayLength(result) < 1) return -1;
    auto* state = reinterpret_cast<History*>(handle);
    uint64_t ticket = 0;
    if (!state || !((state->width == 768 && state->height == 432) ||
        (state->width == 1280 && state->height == 720))) return -1;
    int n = fb::mobile::prepare(state, direct(env, rgba, 0, w*h*4), w, h,
        direct(env, scratch, 0, state->width * state->height * 4), direct(env, packet, 0, fb::mobile::limit),
        seq, base, ticket, fast == JNI_TRUE);
    if (n > 0) {
        jlong out = static_cast<jlong>(ticket);
        env->SetLongArrayRegion(result, 0, 1, &out);
        if (!env->ExceptionCheck()) return n;
    }
    if (ticket) finish_frame(state, ticket, false);
    return -1;
}

extern "C" JNIEXPORT jint JNICALL Java_lab_frame_NativeFrameBridge_finish(
        JNIEnv*, jclass, jlong handle, jlong ticket, jboolean accepted) {
    return finish_frame(reinterpret_cast<History*>(handle), uint64_t(ticket), accepted == JNI_TRUE);
}

extern "C" JNIEXPORT jboolean JNICALL Java_lab_frame_NativeFrameBridge_decode(
        JNIEnv* env, jclass, jobject packet, jint offset, jint length, jobject pixels,
        jint start, jint width, jint height) {
    if (width < 1 || width > 1280 || height < 1 || height > 720) return JNI_FALSE;
    auto* src = direct(env, packet, offset, length);
    const int count = width * height * 4;
    auto* dst = direct(env, pixels, start, count);
    if (!src || !dst || decode_bgra(src, length, 0, length, dst, count, 0,
                                    width * 4, width, height)) return JNI_FALSE;
    for (int i = 0; i < count; i += 4) std::swap(dst[i], dst[i + 2]);
    return JNI_TRUE;
}
