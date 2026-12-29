# Sound is processed and mixed in the native audio callback

Kitara's audio callback does more than copy frames: it is where the volume is applied, and where fades, the equaliser, each **Track**'s gain and the mix of two **Tracks** go. C# decodes and resamples into a native ring ahead of time; everything that a user can change while music plays happens after that ring, in the native wrapper. In the first design the callback only copied one ring that was already mixed. The ring holds up to about a second, to survive slow disks and garbage collections, so every change made before it is heard up to a second late. After the ring, a change is heard with the next buffer of the device.

The callback is C, not C#: a managed callback can be stopped by the garbage collector at any time. It never allocates, locks or waits. A setting reaches it as one complete value swapped in atomically, and a change ramps over a few milliseconds so it doesn't click. A setting that changes nothing (a gain of 1) leaves the samples bit for bit as they were.

## Considered options

- Processing in C# before the ring (the first design): simpler, but heard up to a second late.
- The same with a much shorter ring: any pause of the garbage collector or the disk becomes an audible gap.
- Clearing and refilling the ring at each change: every step of a volume slider would decode the last second again, and compressed files would have to be sought.
- The volume of the operating system or the device: not available or not the same on every system and mode, and it covers only the volume.

## Consequences

Processing is written and tested in C. The device callback and the capture output that tests read from share one function, so tests measure exactly what a device plays. What is in the ring is unprocessed: the position is counted from it, and a seek replaces its content without touching the volume.

A fade out ends in the callback too: at silence it stops taking frames from the ring until the next fade in. So nothing is lost between the end of a fade and the moment C# acts on it (stops the device, closes the file or puts another in its place), and a pause resumes at the very next frame. A seek while music plays uses the same hold: the new place is found and decoded while the old one still plays, which is then cut over 5 ms, and the new one rises over 5 ms.
