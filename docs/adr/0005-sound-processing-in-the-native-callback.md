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

Each **Track** has its own ring, a deck, and there are two: one for the Track that plays and one for the Track that follows it. The producer says at which frame a Track ends, not merely that it has ended, so the callback reads up to exactly that frame and fills the rest of the same buffer from the other deck. Joining is therefore part of the callback, not something C# has to be in time for: C# only says beforehand that the other deck may follow, and can take that back until the callback has crossed over. Whether it was still in time is one atomic exchange, so C# always knows which Track is heard. A skip uses the same two decks: the new Track is prepared beside the old one and takes over once that is silent. With one ring, a Track once written could only have been taken back by clearing the ring of what still had to play, and two Tracks could not overlap or have settings of their own.

A crossfade is the same crossing over, only earlier: C# says beforehand at which frame of the playing Track the other deck starts, and for how long both are read. In that time the callback takes the same number of frames from each and mixes them with the gains of the overlap, before the volume and before the fade of a pause or a stop. So a pause stops both decks at one frame and resumes both there, and a skip or a stop fades out what is heard, whatever it is made of. When the frames of one of them are late, both wait, so they never slip against each other. If the old Track has nothing more to give for 200 ms, as on a disk that stalls, C# cuts it and the new one goes on alone; a cut never waits for the old Track's frames. There are only two decks, so the Track after the next is prepared once the old one is silent; that is why a Track that is too short for this doesn't overlap. A Track that the user starts can overlap the one that plays too: C# then asks for the crossing at the frame the output is at. If two are heard already, the older one is cut over 5 ms first, which frees its deck, so there are never more than two.

How long a Track that takes over plays before its producer has to deliver more is given in time (about 100 ms), not in frames, so it is the same at every output rate.

A resampler needs samples on both sides of each one it makes, and at the edges of a file it has none: with silence in their place, a tone cut into two files clicks at up to −20 dBFS when it is joined again at another rate. So the samples before the first and after the last are predicted from those next to them (linear prediction), and what is made of them is cut off again. This needs nothing of the other file, so a Track sounds the same whatever comes before or after it.
