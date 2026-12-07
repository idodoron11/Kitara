#include "ka_convert.h"

void ka_f32_to_s32_exact(int32_t* dst, const float* src, size_t count)
{
    for (size_t i = 0; i < count; i++) {
        double x = (double)src[i] * 2147483648.0;
        dst[i] = x >= 2147483647.0 ? INT32_MAX : (x <= -2147483648.0 ? INT32_MIN : (int32_t)x);
    }
}
