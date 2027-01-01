#include "ka_convert.h"

#include <string.h>

static int32_t convert(float sample)
{
    double x = (double)sample * 2147483648.0;
    if (x != x) return 0;
    return x >= 2147483647.0 ? INT32_MAX : (x <= -2147483648.0 ? INT32_MIN : (int32_t)x);
}

void ka_f32_to_s32_exact(void* dst, const void* src, size_t count)
{
    unsigned char* to = (unsigned char*)dst;
    const unsigned char* from = (const unsigned char*)src;
    for (size_t i = 0; i < count; i++) { /* copied out and in, as the memory can't be of both types at once */
        float sample;
        memcpy(&sample, from + i * sizeof sample, sizeof sample);
        int32_t converted = convert(sample);
        memcpy(to + i * sizeof converted, &converted, sizeof converted);
    }
}
