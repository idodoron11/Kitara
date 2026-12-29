/* Kitara native wrapper: the audio output behind Kitara.Audio's output seam.
 *
 * An output owns a ring of interleaved f32 frames (about 1 s at the output's rate) and one
 * consumer of it:
 *   KA_BACKEND_DEVICE   miniaudio, shared mode, the OS default playback device (the product);
 *   KA_BACKEND_CAPTURE  no device: whoever calls ka_output_capture_drain is the consumer (tests);
 *   KA_BACKEND_NULL     miniaudio's null backend, a real device thread with no sound (CI lifecycle tests).
 *
 * The device callback takes frames out of the ring, applies the volume and the fade, zero-fills any
 * shortfall and counts them; a capture output runs the same code. It never allocates, locks or
 * waits. Processing sits behind the ring so that a change is heard at once, not after what is
 * buffered: settings reach the callback as whole values swapped in atomically. Nothing calls back
 * into the host: there is no callback registration in this API, so no managed code ever runs on the
 * audio thread. Notifications (device lost, errors) are delivered by a host thread blocking in
 * ka_output_wait_events.
 *
 * Shared mode only. The wrapper never changes a device's sample rate, exclusive state or the
 * system's default device: it opens the default device as it is, at its own rate.
 *
 * Threads: one producer thread calls ka_output_write / ka_output_writable / ka_output_flush; the
 * control calls (open, start, stop, fade_out, fade_in, close, destroy) must not overlap each other,
 * nor, except for the fades, the producer. ka_output_set_volume, ka_output_is_faded_out,
 * ka_output_frames_consumed, ka_output_read_position and ka_output_underrun_frames may be called from
 * any thread. */
#ifndef KITARA_AUDIO_H
#define KITARA_AUDIO_H

#include <stdint.h>

#if defined(_WIN32)
#  if defined(KA_BUILDING)
#    define KA_API __declspec(dllexport)
#  else
#    define KA_API __declspec(dllimport)
#  endif
#else
#  define KA_API __attribute__((visibility("default")))
#endif

#ifdef __cplusplus
extern "C" {
#endif

typedef struct ka_output ka_output;

enum ka_backend {
    KA_BACKEND_DEVICE = 0,
    KA_BACKEND_CAPTURE = 1,
    KA_BACKEND_NULL = 2
};

enum ka_result {
    KA_OK = 0,
    KA_ERROR_INVALID_ARGUMENT = -1,
    KA_ERROR_OUT_OF_MEMORY = -2,
    KA_ERROR_NO_DEVICE = -3,          /* no backend or no output device could be opened */
    KA_ERROR_DEVICE_FAILED = -4,      /* the device opened but failed to start or stop */
    KA_ERROR_FORMAT_UNSUPPORTED = -5, /* the device does not run at the requested rate */
    KA_ERROR_NOT_OPEN = -6
};

/* Bits returned by ka_output_wait_events. */
enum ka_event {
    KA_EVENT_DEVICE_LOST = 1, /* the device stopped without being asked to */
    KA_EVENT_ERROR = 2,       /* the backend reported an error while running; see ka_output_error_message */
    KA_EVENT_WAKE = 4         /* ka_output_wake was called: the waiter should exit */
};

KA_API int ka_output_create(int backend, ka_output** output);
/* Closes the output if open and frees it. No thread may be inside ka_output_wait_events. */
KA_API void ka_output_destroy(ka_output* output);

/* Opens the output for interleaved f32 frames. sampleRate 0 means the device's own rate. A device
 * or null output refuses any other rate than the device's (miniaudio's resampler is never used).
 * A capture output with sampleRate 0 runs at 48000. *actualSampleRate receives the rate. */
KA_API int ka_output_open(ka_output* output, uint32_t channels, uint32_t sampleRate, uint32_t* actualSampleRate);
KA_API int ka_output_start(ka_output* output);
KA_API int ka_output_stop(ka_output* output);
KA_API void ka_output_close(ka_output* output);

/* Producer calls. Never block (a flush while the output runs may spin for the length of one
 * consumer copy). */
KA_API uint32_t ka_output_write(ka_output* output, const float* frames, uint32_t frameCount);
KA_API uint32_t ka_output_writable(ka_output* output);
/* Drops every frame written so far and puts the given frames (none: NULL and 0) in their place, in
 * one step for the consumer: its next read finds them, so a seek leaves no gap. While the output runs
 * the consumer drops the old frames at its next read; while it is stopped they go at once. Either
 * way their space is writable when this returns. Returns how many of the given frames fitted: at
 * least 4096 do. A flush does not end "frames expected": if it brings no frames and none are written
 * after it, the silence is an underrun. */
KA_API uint32_t ka_output_flush(ka_output* output, const float* frames, uint32_t frameCount);

/* Sets the gain on everything the output plays, clamped to 0 (silent) .. 1 (samples unchanged, as at
 * first). It acts behind the ring, on what the device takes next, and ramps there over 5 ms so it
 * does not click; a stopped output starts at it. It outlives close and open. Any thread. */
KA_API void ka_output_set_volume(ka_output* output, float gain);

/* Fades everything the output plays down to silence, from the level it has reached, and then holds: no
 * frame is taken from the ring until the next fade in, though the device runs on. The gain is
 * 1 - ln(p) / ln(100), p being the per cent of the time gone by, from 1 to 100; as short as 5 ms, the
 * least it takes, it is a straight line. A fade out under way is never made longer. It acts behind the
 * ring and beside the volume, as that does. A stopped output holds at once. A fade out also comes to
 * its end when the stream does. */
KA_API void ka_output_fade_out(ka_output* output, uint32_t milliseconds);
/* Ends a hold or turns a fade out around: up to full level in a straight line that takes this long
 * from silence, and less from a level already reached. 0 is full level at once, for the start of a
 * file. A stopped output does this from silence, once it starts. */
KA_API void ka_output_fade_in(ka_output* output, uint32_t milliseconds);
/* Whether the fade out asked for last has reached silence, so that the output holds. */
KA_API int ka_output_is_faded_out(ka_output* output);

/* Frames the consumer has taken from the ring since open (flushed frames are not counted). */
KA_API uint64_t ka_output_frames_consumed(ka_output* output);

/* The consumer's place in the stream of written frames since open: every frame written before it
 * has been played or dropped by a flush. Right after a flush is applied it equals the number of
 * frames written before the flush, so a host can place the frames it writes after a flush. */
KA_API uint64_t ka_output_read_position(ka_output* output);

/* Producer call: no frames follow until the next write, so the silence the device plays after the
 * last frame is not an underrun. The next write with frames ends that state. */
KA_API void ka_output_end_of_stream(ka_output* output);
/* Silent frames the device callback played, other than in a hold, because the ring ran dry while
 * frames were expected (after a write and before end of stream), since open. Capture outputs never
 * underrun. */
KA_API uint64_t ka_output_underrun_frames(ka_output* output);

/* Capture outputs only: takes up to frameCount frames into dst, as fast as the caller likes.
 * Returns 0 while the output is stopped, like a stopped device. */
KA_API uint32_t ka_output_capture_drain(ka_output* output, float* dst, uint32_t frameCount);
/* Capture outputs only: raise notifications as a device would (for tests of the host's handling). */
KA_API int ka_output_capture_raise(ka_output* output, uint32_t events, const char* message);

/* Blocks until at least one event is pending, then returns and clears the pending bits. */
KA_API uint32_t ka_output_wait_events(ka_output* output);
/* Makes ka_output_wait_events return KA_EVENT_WAKE. */
KA_API void ka_output_wake(ka_output* output);
/* Copies the last error message (UTF-8, NUL-terminated); returns its length. */
KA_API int ka_output_error_message(ka_output* output, char* buffer, int bufferSize);

#ifdef __cplusplus
}
#endif

#endif
