/* PROTOTYPE: is f32 -> s32 through miniaudio exact for 24-bit (and 16-bit) source samples? */
#define MINIAUDIO_IMPLEMENTATION
#define MA_NO_DEVICE_IO
#include "miniaudio_patched.h"
#include <stdio.h>
int main(void) {
    enum { N = 1 << 16 };
    static float f[N]; static ma_int32 s[N]; static ma_int16 s16[N];
    int bad24 = 0, bad16 = 0, i, ex = -1;
    for (i = 0; i < N; i++) { int n = (i - N/2) * 127 + 3; f[i] = (float)(n / 8388608.0); }   /* 24-bit values as FFmpeg's s32->flt gives them */
    ma_pcm_f32_to_s32(s, f, N, ma_dither_mode_none);
    for (i = 0; i < N; i++) { int n = (i - N/2) * 127 + 3; if ((s[i] >> 8) != n) { bad24++; if (ex < 0) ex = i; } }
    printf("24-bit through f32->s32: %d of %d samples changed", bad24, N);
    if (ex >= 0) { int n = (ex - N/2) * 127 + 3; printf(" (e.g. %d -> %d)", n, s[ex] >> 8); }
    printf("\n");
    for (i = 0; i < N; i++) f[i] = (float)((i - N/2) / 32768.0);
    ma_pcm_f32_to_s16(s16, f, N, ma_dither_mode_none);
    for (i = 0; i < N; i++) if (s16[i] != (i - N/2)) bad16++;
    printf("16-bit through f32->s16: %d of %d samples changed\n", bad16, N);
    /* Kitara path: exact f32 -> s32 in the wrapper, then miniaudio's s32 -> device format. */
    {
        static ma_int16 o16[N]; static ma_uint8 o24[N * 3];
        int b16 = 0, b24 = 0;
        for (i = 0; i < N; i++) { int n = (i - N/2) * 127 + 3; f[i] = (float)(n / 8388608.0); s[i] = (ma_int32)((double)f[i] * 2147483648.0); }
        ma_pcm_s32_to_s24(o24, s, N, ma_dither_mode_none);
        for (i = 0; i < N; i++) { int n = (i - N/2) * 127 + 3; int v = (o24[i*3] | (o24[i*3+1] << 8) | (o24[i*3+2] << 16)); if (v & 0x800000) v -= 0x1000000; if (v != n) b24++; if ((s[i] >> 8) != n) b24++; }
        for (i = 0; i < N; i++) { f[i] = (float)((i - N/2) / 32768.0); s[i] = (ma_int32)((double)f[i] * 2147483648.0); }
        ma_pcm_s32_to_s16(o16, s, N, ma_dither_mode_none);
        for (i = 0; i < N; i++) if (o16[i] != (i - N/2)) b16++;
        printf("Kitara path 24-bit (s32 and s24 device): %d changed; 16-bit (s16 device): %d changed\n", b24, b16);
    }
    return 0;
}
