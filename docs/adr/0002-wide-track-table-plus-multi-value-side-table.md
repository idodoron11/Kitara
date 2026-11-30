# Library database: wide track table plus multi-value side table

Each **Library**'s SQLite database keeps one `track` row per **Track**, with one column per stored field. The columns are generated from the field registry, and MusicBee's field code is each field's permanent id. A **Multi-value field** keeps its whole ordered list in its column, the values separated by U+001F (unit separator), so the track list reads, sorts and searches one column with no joins. A `track_value` side table (track, field, position, value, role), indexed on field and value and rewritten in the same transaction as the column, answers every per-value question: browsing an artist or genre, filters such as "Genre is Jazz", artist roles, and counts per value.

U+001F replaces the NUL that MusicBee uses internally, because SQLite's text functions, `LIKE` and sorting treat a NUL as the end of the text. Control characters are stripped from tag values when they are read, so the separator cannot clash with real text. NUL remains only at the edges: inside ID3 frames, and when importing a MusicBee `.mbl`.

## Considered options

- Entity-attribute-value rows (one row per track, field and value): flexible, but every track-list row and every sort needs joins, which is too slow for 100k-track lists.
- Real columns plus one JSON column for the rest: sorting and filtering on fields inside the JSON is slow and awkward.
- Wide table alone: every per-value question means splitting strings in code over every row.
- Side table alone: the track list needs a join and string re-assembly for every row.
- JSON arrays instead of U+001F in the column: escaping-safe and queryable, but sorting, `LIKE` and the search index would see brackets and quotes, and the side table already covers per-value queries.

## Consequences

Each list is stored twice, and every write to a **Multi-value field** must update both copies in one transaction. Adding a stored field is a schema migration. Virtual tags are computed, never stored as fields.
