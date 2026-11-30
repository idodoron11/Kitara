# Library settings and views live in the library database

MusicBee keeps per-library settings in a file beside its library and each playlist's view inside the playlist's `.mbp` file. Kitara instead stores **Library settings** and every navigator node's view (layout, columns, sort, grouping, panel overrides, named saved views) inside the library's SQLite database. That makes a library one unit to back up, move and restore, with no side file that can drift from the database, and keeps "copy view to" and "default view" inside one store. **Preferences** and **UI state** stay in JSON files in the user's settings folder.

## Considered options

- A JSON library-settings file beside the database (MusicBee's layout): editable by hand, but backup and restore can pair a database with the wrong settings file.
- Views in the preferences file: breaks when a library is moved or opened on another machine.

## Consequences

Library settings are not editable by hand, and the MusicBee importer must map `MusicBeeLibrarySettings.ini` and each `.mbp` view into database rows.
