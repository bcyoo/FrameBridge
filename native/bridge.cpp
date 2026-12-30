#include <jni.h>
#include "tiles.h"
#include <array>

extern "C" JNIEXPORT jlong JNICALL Java_lab_frame_NativeFrameBridge_create(JNIEnv*,jclass,jint w,jint h) {
    return reinterpret_cast<jlong>(start_history(w,h));
}

extern "C" JNIEXPORT jint JNICALL Java_lab_frame_NativeFrameBridge_regions(
    JNIEnv* env,jclass,jlong state,jobject bytes,jint offset,jint remaining,jint stride,jintArray output) {
    if (!bytes || !output || env->GetArrayLength(output)<256) return -1;
    auto* p=static_cast<uint8_t*>(env->GetDirectBufferAddress(bytes));
    const jlong length=env->GetDirectBufferCapacity(bytes);
    if (!p || offset < 0 || remaining < 1 || jlong(offset) + remaining > length) return -1;
    std::array<RectI,64> patches{};
    const int n=compare_frame(reinterpret_cast<History*>(state),p+offset,
        remaining,stride,32,patches.data(),64,false);
    if(n<=0) return n;
    std::array<jint,256> result{};
    for(int i=0;i<n;i++){
        auto r=patches[i];
        result[i*4]=r.x;
        result[i*4+1]=r.y;
        result[i*4+2]=r.width;
        result[i*4+3]=r.height;
    }
    env->SetIntArrayRegion(output,0,4*n,result.data());
    return n;
}

extern "C" JNIEXPORT void JNICALL Java_lab_frame_NativeFrameBridge_release(JNIEnv*,jclass,jlong handle) {
    auto* state=reinterpret_cast<History*>(handle);
    stop_history(state);
    destroy_history(state);
}
