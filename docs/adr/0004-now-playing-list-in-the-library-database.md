# The Now Playing list lives in the library database

MusicBee keeps the **Now Playing list** as a playlist file, `NowPlaying.mbp`, in the library folder, with the player state (playing **Entry**, position, **Queued entries**, **Skip list**, where the list came from) appended to it. Kitara keeps the same information in tables in the library's SQLite database instead, so each **Library** has its own list, as in MusicBee. The position is written every 5 s and on pause, stop and exit, so a crash loses little. Shuffle on or off, the shuffle settings, the repeat mode and the start-up options are **Preferences**, as MusicBee keeps them in its settings file.

## Considered options

- An `.mbp`-like file beside the database (MusicBee's layout): a backup or restore could pair a database with a list from another state, and writing the position every 5 s means rewriting the whole file.
- One list for the whole app in the settings folder: the list would point at **Tracks** of a library that is no longer open.

## Consequences

The list is not readable outside Kitara; the MusicBee data importer maps `NowPlaying.mbp` into these tables. Entries outside the **Library** are stored by path. Switching libraries switches the list with them.
