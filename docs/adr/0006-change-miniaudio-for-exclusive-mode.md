# miniaudio is changed at build time for exclusive mode

Kitara opens devices with miniaudio. In shared mode its documented settings are enough. In **exclusive mode** they are not. On Windows, miniaudio opens the device in the default format that Windows has set for it, whatever rate it is asked for, and converts to that by itself. So a **Track** would be resampled by miniaudio, and on some devices cut to 16 bits, which is what exclusive mode is there to avoid. No setting of miniaudio changes this.

On Linux exclusive mode is ALSA's `hw:` device of a sound card, which converts nothing. There miniaudio takes the nearest format and rate, and converts to those; it waits, maybe forever, for a card that is in use, also in shared mode when ALSA can't share the card; it knows only one of the two ways to put 24 bits into 32; and it starts the card before it has anything to play, so the first milliseconds would be lost.

So the build changes miniaudio in its own copy (`native/cmake/patch_miniaudio.cmake`):

- **On Windows** the device is asked for the rate of the Track, in the deepest format it takes, or not opened at all. The reason of a failure is kept, so "in use" and "refused" can be told apart. And miniaudio no longer asks a device about its exclusive formats just to describe it, which it did at every open, also in shared mode. All else about WASAPI stays miniaudio's.
- **On Linux** a card is asked for the rate of the Track, in its deepest integer format, or not opened at all. It says at once that it is in use, and it starts with the first frames. One change reaches shared mode: without a sound server, a card that the user chose there is opened without waiting too, as it would hold up all of Kitara while another program has it. Shared mode on the default device and through a sound server is miniaudio's own.

On Windows it was measured on two real outputs of one computer before it was built. Unchanged, miniaudio opened both at 48 kHz for a file of 44.1 kHz, and one of them with 16 bits. Changed, both ran at 44.1 kHz with 32-bit samples. Its conversion from floating point to integers was measured too: about half of the 24-bit samples and almost all 16-bit ones came out one step too low. For that nothing in miniaudio is changed: Kitara converts to 32-bit integers itself, exactly, and leaves only the cutting of empty bits to miniaudio.

What is said of ALSA comes from reading miniaudio 0.11.26 and from tests with a stand-in for ALSA's library. It has not been measured on a real card.

## Considered options

- A WASAPI output of Kitara's own, beside miniaudio: a second implementation of threads, events and lost devices, for the sake of one search for a format.
- A fork of miniaudio, as with TagLib#: more to keep up than a few short changes that are visible in one file.
- Setting the device's default format in Windows before opening it: that changes the user's system, and stays when Kitara crashes.

## Consequences

miniaudio is pinned by its version and hash, and each change must fit exactly once: with another version that differs there, the build stops and says where. The changes can go when miniaudio opens an exclusive device at the rate and depth asked for, or says that it can't.

The tests replace Windows, and ALSA and PulseAudio, below miniaudio, so they see the bytes a device gets, and never take a real device from anybody.
