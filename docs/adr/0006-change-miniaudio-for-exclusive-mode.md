# miniaudio is changed at build time for exclusive mode on Windows

Kitara opens devices with miniaudio. In shared mode its documented settings are enough. In **exclusive mode** they are not: miniaudio opens the device in the default format that Windows has set for it, whatever rate it is asked for, and converts to that by itself. So a **Track** would be resampled by miniaudio, and on some devices cut to 16 bits, which is what exclusive mode is there to avoid. No setting of miniaudio changes this.

So the build changes four places in its copy of miniaudio (`native/cmake/patch_miniaudio.cmake`). The device is asked for the rate of the Track, in the deepest format it takes, or not opened at all; the reason of a failure is kept, so "in use" and "refused" can be told apart; and miniaudio no longer asks a device about its exclusive formats just to describe it, which it did at every open, also in shared mode. All else about WASAPI stays miniaudio's.

It was measured on two real outputs of one computer before it was built. Unchanged, miniaudio opened both at 48 kHz for a file of 44.1 kHz, and one of them with 16 bits. Changed, both ran at 44.1 kHz with 32-bit samples. Its conversion from floating point to integers was measured too: about half of the 24-bit samples and almost all 16-bit ones came out one step too low. For that nothing in miniaudio is changed: Kitara converts to 32-bit integers itself, exactly, and leaves only the cutting of empty bits to miniaudio.

## Considered options

- A WASAPI output of Kitara's own, beside miniaudio: a second implementation of threads, events and lost devices, for the sake of one search for a format.
- A fork of miniaudio, as with TagLib#: more to keep up than four short changes that are visible in one file.
- Setting the device's default format in Windows before opening it: that changes the user's system, and stays when Kitara crashes.

## Consequences

miniaudio is pinned by its version and hash, and each change must fit exactly once: with another version that differs there, the build stops and says where. The changes can go when miniaudio opens an exclusive device at the rate and depth asked for, or says that it can't.

The tests replace Windows below miniaudio, so they see the bytes a device gets, and never take a real device from anybody.
