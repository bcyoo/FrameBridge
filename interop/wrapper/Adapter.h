#pragma once
void* allocate_history(int width,int height) noexcept;
void discard_history(void* state) noexcept;
int count_regions(void* state,unsigned char* pixels,int length,int stride) noexcept;
