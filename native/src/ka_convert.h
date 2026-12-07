/* Sample conversion that keeps source bits.
 *
 * A 16- or 24-bit source sample n reaches the ring as n/2^15 or n/2^23 (FFmpeg's integer to
 * float conversion). Scaling by exactly 2^31 turns it back into n<<16 or n<<8, so miniaudio's
 * s32 to s24/s16 step (a plain shift) hands the device the source bits unchanged. miniaudio's
 * own f32 to s32/s16 conversion does not (Audio engine spike, bitperfect_check). The exclusive
 * output of milestone 05 converts with this; shared output stays f32. */
#ifndef KA_CONVERT_H
#define KA_CONVERT_H

#include <stddef.h>
#include <stdint.h>

void ka_f32_to_s32_exact(int32_t* dst, const float* src, size_t count);

#endif
