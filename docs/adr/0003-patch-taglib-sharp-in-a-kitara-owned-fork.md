# Tags: patch TagLib# in a Kitara-owned fork

Kitara reads and writes tags with TagLib#, built from source from a Kitara-owned fork kept as a git submodule under `external/`, not from the 2.3.0 NuGet package. TagLib# 2.3.0 reads ID3v2.3 text only up to the first NUL (so a list of artists comes back as the first artist), splits "AC/DC" on `/`, writes lists joined with `/`, and drops `RVAD`, `EQUA`, `TRDA` and `TSIZ` on every save, even a save with no edits. The patch for these was 2 files and about 20 lines, cost no speed and passed the upstream tests. A layer over the unmodified package needed 159 lines of a second ID3 parser, was about 30% slower on v2.3 files, and lost data whenever a save skipped the layer's prepare step. Upstream has been inactive since 2022, so the fork is cheap to keep.

The fork also carries the fixes neither approach gave on its own: new AIFF and DSF tags written as ID3v2.2, the DSF header size left one byte too large, M4A and WMA lists written as one joined string, and the comment and lyrics language taken from the OS locale. Each patch carries an upstream-style test and is offered upstream where that makes sense. It also adds new file classes, read and write, for the types TagLib# lacks: Speex and Ogg FLAC (Ogg codec classes), TAK, OptimFROG, TTA and AC3 (APEv2 at the end of the file), DSDIFF, and `.dsd` detected by content. Writing them needs only one more change to existing TagLib# code: a DSF save must not leave old tag bytes behind when the new tag is shorter.

## Considered options

- A Kitara layer over the unmodified NuGet package (preferred at first, to avoid patches): rejected on the measured cost and the silent-data-loss trap.
- Native TagLib with a C++ shim: Kitara would build, sign and ship another native library per OS; no TAK, OptimFROG or AC3.
- TagLibSharp2: pre-1.0, drops every unmodelled frame on save, sealed classes, splits "AC/DC".
- ATL.NET: lost a `POPM` owner, corrupted `RVAD`, and is about 2x slower.

## Consequences

Kitara builds the fork with the solution and must publish the modified source under LGPL-2.1. Rebasing onto a future upstream release is Kitara's job. Only Kitara's tag module uses TagLib# types; the rest of Kitara reads and writes fields through it.
