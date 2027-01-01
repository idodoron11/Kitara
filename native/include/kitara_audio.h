/* Kitara native wrapper: the audio output behind Kitara.Audio's output seam.
 *
 * An output owns two decks, each a ring of interleaved f32 frames (1 s, or as ka_output_resize_deck says)
 * for the stream of one file, and one consumer of them:
 *   KA_BACKEND_DEVICE   miniaudio, a playback device or the OS default one (the product);
 *   KA_BACKEND_CAPTURE  no device: whoever calls ka_output_capture_drain is the consumer (tests);
 *   KA_BACKEND_NULL     miniaudio's null backend, a real device thread with no sound (CI lifecycle tests, long runs).
 *
 * One deck plays while the next file waits in the other. Where the stream of the playing deck ends,
 * the callback goes on with the first frame of the other one, if the host asked for that join. The
 * join can also overlap: then both are heard together for a while, before the end of the first.
 *
 * The device callback takes frames out of the playing deck, applies that deck's equaliser, then the volume
 * and the fade, zero-fills any shortfall and counts them; a capture output runs the same code. It never
 * allocates, locks or waits. Processing sits behind the decks so that a change is heard at once, not after what is
 * buffered: settings reach the callback as whole values swapped in atomically. Nothing calls back
 * into the host: there is no callback registration in this API, so no managed code ever runs on the
 * audio thread. Notifications (device lost, errors, another default device) are delivered by a host thread
 * blocking in ka_output_wait_events. They only say that something happened: what follows from it, such as
 * opening another device, is for the host's control thread.
 *
 * In shared mode a device is opened as it is, at its own rate: its rate, exclusive state and the system's
 * default device are never changed. In exclusive mode, only when the host asks for it and names the device, it has the
 * device to itself, at the rate asked for and with integer samples: while the volume is 1, no equaliser acts and
 * nothing fades, samples of up to 24 bits reach the device as they were in a mono or stereo file.
 *
 * Threads: one producer thread for each deck calls ka_output_write / ka_output_writable /
 * ka_output_flush / ka_output_resize_deck / ka_output_end_of_stream; the control calls (list_devices, open, silence, reopen,
 * has_default_moved, start, stop, set_join, set_overlapping_join, end_overlap, play_deck, fade_out, fade_in, close, destroy) must not
 * overlap each other, nor, for open, reopen, start, stop, close and destroy, a producer. ka_output_set_volume,
 * ka_output_set_equaliser, ka_output_is_faded_out, ka_output_is_silenced, ka_output_has_failed, ka_output_ticks, ka_output_playing_deck, ka_output_is_overlapping, ka_output_frames_consumed, ka_output_read_position and
 * ka_output_underrun_frames may be called from any thread. */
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
    KA_ERROR_NOT_OPEN = -6,
    KA_ERROR_DEVICE_IN_USE = -7,      /* exclusive mode: another program uses the device */
    KA_ERROR_EXCLUSIVE_REFUSED = -8,  /* the device is there, but not for exclusive mode */
    KA_ERROR_NOT_SHARED = -9          /* the device is only there for exclusive mode: nothing in shared mode is known to be the same */
};

/* Bits returned by ka_output_wait_events. */
enum ka_event {
    KA_EVENT_DEVICE_LOST = 1, /* the open device has gone, or stopped without being asked to */
    KA_EVENT_ERROR = 2,       /* the backend reported an error while running, and the device is still there as far as
                                 the system says (on Windows; elsewhere this is not asked); see ka_output_error_message */
    KA_EVENT_WAKE = 4,        /* ka_output_wake was called: the waiter should exit */
    KA_EVENT_DEFAULT_CHANGED = 8 /* the system has another default device; see ka_output_has_default_moved */
};

/* A playback device. The texts are UTF-8 and NUL-terminated. */
typedef struct ka_device {
    char id[256];       /* the system's own; another backend has other ones */
    char name[256];     /* what the system shows the user */
    char cardId[256];   /* the id of the same device in exclusive mode, only from ka_list_devices on Linux; else, or when it is no card's or nobody says, empty */
    int isDefault;      /* the system's default one */
} ka_device;

/* Lists the playback devices there are now for shared or for exclusive mode, over a connection of its own to the system, so that nothing
 * that plays is disturbed. Fills up to capacity of them and returns how many there are, or a ka_result
 * below 0. It can take a while. Any thread. Only on Linux the modes have different devices: exclusive mode has those of
 * the sound cards (ALSA's hw:), and a sound server, as most desktops have, has its own for shared mode. */
KA_API int ka_list_devices(int backend, int exclusive, ka_device* devices, int capacity);

KA_API int ka_output_create(int backend, ka_output** output);
/* Closes the output if open and frees it. No thread may be inside ka_output_wait_events. */
KA_API void ka_output_destroy(ka_output* output);

/* As ka_list_devices, over the output's own connection as long as that works: the devices for shared mode, and behind them those
 * for exclusive mode where they are others. A control call. A capture output has none. */
KA_API int ka_output_list_devices(ka_output* output, ka_device* devices, int capacity);

/* Opens the output for interleaved f32 frames, on the device with this id (as listed), or on the system's
 * default device for NULL. sampleRate 0 means the device's own rate. A device
 * or null output refuses any other rate than the device's (miniaudio's resampler is never used).
 * A capture output with sampleRate 0 runs at 48000. *actualSampleRate receives the rate.
 * Exclusive: the device, which must be named, is this output's alone until it closes, also while it is stopped, and
 * runs at sampleRate in the deepest integer format it has. If it refuses that rate, it runs at its own one: the host
 * compares, and resamples. The frames must be stereo. A device that takes only more channels gets them on its front left
 * and right ones, and silence on the others; if it doesn't say which those are, it is refused.
 * A device listed for the other mode stands for the same one in this mode. One that has none is refused exclusively
 * (KA_ERROR_EXCLUSIVE_REFUSED), and in shared mode gives KA_ERROR_NOT_SHARED.
 * KA_ERROR_DEVICE_IN_USE and KA_ERROR_EXCLUSIVE_REFUSED say that it could not be had like that, but maybe in shared
 * mode: not when the other program has it exclusively, which is KA_ERROR_NO_DEVICE there. */
KA_API int ka_output_open(ka_output* output, uint32_t channels, uint32_t sampleRate, const char* deviceId, int exclusive, uint32_t* actualSampleRate);
/* Has everything the output plays fall silent within 5 ms, without a click, whatever fades are under way,
 * and hold there: no more frames are taken until ka_output_reopen. ka_output_is_silenced says when it does, and when
 * stopping or closing the device takes nothing away that is still to be heard (when the device has played what
 * it was given: a period or two later, on ALSA a period more than its whole buffer, and on Windows two buffers in
 * exclusive mode). A device that takes no more frames without saying so never gets there; one that has failed, or is not started, holds already. */
KA_API void ka_output_silence(ka_output* output);
KA_API int ka_output_is_silenced(ka_output* output);
/* Closes the open device and opens another one, or the same again, with empty decks whose positions start
 * at 0, and stopped. The rest goes on as it was, also at another rate: which deck plays, an overlap with the gains
 * reached, a fade or a hold. Only a join that was asked for is taken back, and an overlap that was being cut is
 * over. The host fills the decks from where each was. The sound comes back over 5 ms if it was silenced. When
 * this fails the output is closed. A closed output that was open before is reopened as it was then: so a host that
 * can't have the device exclusively goes on with it in shared mode. */
KA_API int ka_output_reopen(ka_output* output, uint32_t sampleRate, const char* deviceId, int exclusive, uint32_t* actualSampleRate);
/* Whether the output was opened on the default device and does not play as that wants any more: another
 * device is the default one now, or the stream was moved to one with another rate. Then it is to be reopened.
 * Until then Windows plays on on the old device, and PulseAudio's server on the new one, resampling by itself;
 * on Core Audio it is silent and takes no frames, since miniaudio's resampler would come in. A stream that the
 * system has moved to a device with the same rate just plays on. A control call; it asks the system. */
KA_API int ka_output_has_default_moved(ka_output* output);
/* Whether the open device has reported that it was lost or failed. It takes no more frames then, so the
 * positions stay for the host to go on from. Any thread. */
KA_API int ka_output_has_failed(ka_output* output);
/* A number that changes as long as the started device asks for frames, about every 10 ms, also in a hold. When it
 * stands still the device is as good as lost: not every system says so. -1 for a capture output, which has no
 * time of its own. Any thread. */
KA_API int64_t ka_output_ticks(ka_output* output);
KA_API int ka_output_start(ka_output* output);
KA_API int ka_output_stop(ka_output* output);
KA_API void ka_output_close(ka_output* output);

/* Producer calls. Never block (a flush while the output runs may spin for the length of one
 * consumer copy). */
KA_API uint32_t ka_output_write(ka_output* output, int deck, const float* frames, uint32_t frameCount);
KA_API uint32_t ka_output_writable(ka_output* output, int deck);
/* Drops every frame written to the deck so far and puts the given frames (none: NULL and 0) in their place, in
 * one step for the consumer: its next read finds them, so a seek leaves no gap. While the output runs
 * the consumer drops the old frames at its next read; while it is stopped they go at once. Either
 * way their space is writable when this returns. Returns how many of the given frames fitted: at
 * least 100 ms do. A flush does not end "frames expected": if it brings no frames and none are written
 * after it, the silence is an underrun. */
KA_API uint32_t ka_output_flush(ka_output* output, int deck, const float* frames, uint32_t frameCount);
/* Changes how much the deck holds, 1 s after ka_output_open and ka_output_reopen, also while the output runs: what it holds
 * plays on without a gap. Returns 1 once that is so. A deck that holds more than that takes nothing more from here on but a flush, and
 * keeps its memory: 0, call this again later. Else an error, and the deck stays as it was. Allocates memory. */
KA_API int ka_output_resize_deck(ka_output* output, int deck, uint32_t milliseconds);
/* Nothing follows what is written to the deck, so the silence after it is not an underrun. Complete: it
 * is the end of the file, and the other deck may join there. Not complete: it only breaks off, as where
 * a seek or a damaged file leaves it, and its last 5 ms fall to silence so that it doesn't click. The next write or flush takes it back. */
KA_API void ka_output_end_of_stream(ka_output* output, int deck, int complete);

/* Control calls, also while the output runs. After ka_output_open deck 0 plays and nothing joins. */
/* Whether the deck that does not play follows the playing one, from its first frame, directly after the
 * last frame of a complete stream (or with the next read, if that is over). A join happens once: the
 * deck that joined then plays, and what follows it has to be asked for again. Returns the deck that
 * plays: taking a join back came too late if that is another than before. A held output does not join. */
KA_API int ka_output_set_join(ka_output* output, int joins);
/* As ka_output_set_join(output, 1), but the other deck starts when the playing one is at `start`, a
 * position as of ka_output_read_position, or with the next read if it is past that. It then is the
 * playing deck, and the old one is still heard beside it while its gain falls to 0 in a straight line:
 * over the rest of the frameCount frames after `start`, or sooner if the end of its stream comes
 * sooner. The new one's gain rises from 0 to 1 in a straight line over fadeInFrames. Whenever the two
 * add up to more than 1, both are divided by their sum. Neither takes less than 5 ms. A stream that is
 * over before `start` is joined at its end, without a fade. Not while a join is asked for already:
 * take that back first. */
KA_API int ka_output_set_overlapping_join(ka_output* output, uint64_t start, uint32_t frameCount, uint32_t fadeInFrames);
/* Whether two decks are heard together. Until that is over, the deck that does not play is not free. */
KA_API int ka_output_is_overlapping(ka_output* output);
/* Cuts an overlap under way short: the old deck falls silent within 5 ms, without a click,
 * also when its frames are late. Does nothing without one. */
KA_API void ka_output_end_overlap(ka_output* output);
/* Plays the given deck from the next read on, whatever is left in the other, and with no join, no
 * overlap and no fade in: a hard change unless the output is held or stopped. The other
 * one is free when this returns (it may spin for the length of one consumer copy). */
KA_API void ka_output_play_deck(ka_output* output, int deck);
KA_API int ka_output_playing_deck(ka_output* output);

/* Sets the gain on everything the output plays, clamped to 0 (silent) .. 1 (samples unchanged, as at
 * first). It acts behind the decks, on what the device takes next, and ramps there over 5 ms so it
 * does not click; a stopped output starts at it. It outlives close and open. Any thread. */
KA_API void ka_output_set_volume(ka_output* output, float gain);

/* Sets the equaliser of one deck: a gain on its frames and then a peaking filter for each band, all in dB.
 * There are 10 bands, an octave wide, at 31.25, 62.5, 125, 250, 500, 1000, 2000, 4000, 8000 and 16000 Hz, or
 * 15 bands, 0.79 octaves wide, at 31.25, 49.2, 77.5, 122, 192.3, 302.9, 477, 751.3, 1183.3, 1863.7, 2935.3,
 * 4623.1, 7281.4, 11468.3 and 18062.5 Hz; or 0 for off, as at first (gains is then ignored). A band from
 * nine tenths of half the sample rate up has no filter. Off, or with every value 0, the samples are unchanged.
 * It acts behind the decks, on what the device takes next, and a change glides over 5 ms so it does not
 * click; a stopped output starts at it, and so does a stream that begins after a flush. A deck that joins
 * another without an overlap goes on with what still rings there, and glides to its own curve. While an
 * equaliser acts, what would leave the output above full scale is cut off there. It outlives close and
 * open. Any thread; it may wait for another that sets one, never for the audio callback. */
KA_API int ka_output_set_equaliser(ka_output* output, int deck, double preAmp, const double* gains, uint32_t bands);

/* Fades everything the output plays down to silence, from the level it has reached, and then holds: no
 * frame is taken from the decks until the next fade in, though the device runs on. The gain is
 * 1 - ln(p) / ln(100), p being the per cent of the time gone by, from 1 to 100; as short as 5 ms, the
 * least it takes, it is a straight line. A fade out under way is never made longer. It acts behind the
 * decks and beside the volume, as that does. A stopped output holds at once. A fade out also comes to
 * its end when the stream does. */
KA_API void ka_output_fade_out(ka_output* output, uint32_t milliseconds);
/* Ends a hold or turns a fade out around: up to full level in a straight line that takes this long
 * from silence, and less from a level already reached. 0 is full level at once, for the start of a
 * file. A stopped output does this from silence, once it starts. */
KA_API void ka_output_fade_in(ka_output* output, uint32_t milliseconds);
/* Whether the fade out asked for last has reached silence, so that the output holds. */
KA_API int ka_output_is_faded_out(ka_output* output);

/* Frames the consumer has played since open (flushed frames are not counted, and those of two decks that are heard together once). */
KA_API uint64_t ka_output_frames_consumed(ka_output* output);

/* The consumer's place in the stream of frames written to the deck since open: every one written before it
 * has been played or dropped by a flush. Right after a flush is applied it equals the number of
 * frames written before the flush, so a host can place the frames it writes after a flush. */
KA_API uint64_t ka_output_read_position(ka_output* output, int deck);

/* Silent frames the device callback played, other than in a hold, because a deck that is heard ran dry while
 * frames were expected (after a write and before end of stream), since open. Capture outputs never
 * underrun. */
KA_API uint64_t ka_output_underrun_frames(ka_output* output);

/* Capture outputs only: takes up to frameCount frames into dst, as fast as the caller likes.
 * Returns 0 while the output is stopped, like a stopped device. One thread, which may be another than the
 * control calls': closing the output waits for a drain under way. */
KA_API uint32_t ka_output_capture_drain(ka_output* output, float* dst, uint32_t frameCount);
/* The same for one that was opened exclusively, as the integers that such a device takes: a sample of 16 or 24 bits is at the
 * top of the 32. 0 for one that wasn't. */
KA_API uint32_t ka_output_capture_drain_s32(ka_output* output, int32_t* dst, uint32_t frameCount);
/* Capture outputs only: raise notifications as a device would (for tests of the host's handling). */
KA_API int ka_output_capture_raise(ka_output* output, uint32_t events, const char* message);

/* Blocks until at least one event is pending, then returns and clears the pending bits. On Windows an error is held
 * back for up to 500 ms while it is found out whether the device was lost. */
KA_API uint32_t ka_output_wait_events(ka_output* output);
/* Makes ka_output_wait_events return KA_EVENT_WAKE. */
KA_API void ka_output_wake(ka_output* output);
/* Copies the last error message (UTF-8, NUL-terminated); returns its length. */
KA_API int ka_output_error_message(ka_output* output, char* buffer, int bufferSize);

#ifdef __cplusplus
}
#endif

#endif
