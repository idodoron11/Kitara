/* Sample conversion that keeps source bits.
 *
 * A 16- or 24-bit source sample n reaches the ring as n/2^15 or n/2^23 (FFmpeg's integer to
 * float conversion). Scaling by exactly 2^31 turns it back into n<<16 or n<<8, so miniaudio's
 * s32 to s24/s16 step (a plain shift) hands the device the source bits unchanged. miniaudio's
 * own f32 to s32/s16 conversion does not. The exclusive output converts with this; shared output
 * stays f32. */
#ifndef KA_CONVERT_H
#define KA_CONVERT_H

#include <stddef.h>
#include <stdint.h>

/* Both hold `count` samples of 4 bytes, and may be the same memory. Full scale and beyond is cut off at the ends of
 * the range, and what is not a number is silence. */
void ka_f32_to_s32_exact(void* dst, const void* src, size_t count);

#endif
