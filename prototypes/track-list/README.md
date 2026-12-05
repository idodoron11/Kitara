# PROTOTYPE: track-list control, V2 (throwaway, never merged)

Branch `prototype/track-list-v2` answers the "Track list prototype V2" ticket
(`.scratch/kitara-build/issues/23-track-list-prototype-v2.md` in musicbee-clone). It starts from V1 (branch
`prototype/track-list`, described below the V2 section) and closes its gaps. Same run command.

## V2: what changed and what was found

### Profiling (new flags)
- `Profiler.cs` reads Avalonia 12.2's own diagnostic meters (enabled by an AppContext switch in the csproj): input, measure,
  arrange and render-recording time on the UI thread, update and render time on the compositor thread. The bench prints
  them per phase, with GC counts and pause time, allocation rate, CPU per OS thread, and row renders and text shapings per frame.
- `--affinity HEX` pins the process (R4 = 55, R2 = 5, R4E = F0000). `--allocs` samples allocations by type.
  `--render angle|sw|wgl|vulkan`, `--comp winui|dcomp|lowlat|redir`, `--uithread`: Avalonia's Windows rendering options.
  `--rtprio`: raise the compositor's render thread. `--nostrip`: V1's row layout. `--nowarm`: no background rank build.
- Native AOT: `dotnet publish prototypes/track-list -c Release -r win-x64 -p:PublishAot=true -o <dir>` (needs
  `vswhere.exe` on PATH, from `C:\Program Files (x86)\Microsoft Visual Studio\Installer`). Builds with no trim/AOT warnings.

### Scrolling: the cause of V1's shortfall
- **V1 re-recorded every visible row on every scroll frame** (26 row renders per frame), not just the rows coming into view.
  In Avalonia 12.2 a change of a visual's `Bounds` *or* `RenderTransform` marks it dirty, and a dirty visual is re-rendered
  (`Visual` lists `BoundsProperty` as affecting render; the compositing renderer re-records every dirty visual).
  Moving each row control therefore re-shaped nothing (text cache) but re-recorded all row drawing.
- **Fix: a moving strip.** Row controls sit still inside one empty `Strip` control; a scroll moves only the strip. Rows move
  inside it only when they show a new row, or when the strip re-bases every 256 rows. The strip overrides `ArrangeOverride`
  (the default re-arranges children at 0,0 every pass, which would dirty them all again).
  Result on 2 cores, 100k, fling: 2 row renders per frame (was 26), UI render recording 0.4 ms p50 (was 2.0), allocation
  3.7 MB/s (was 23), 1 GC in 5 s (was 7).
- **JIT tiering** used about a quarter of a core for the first seconds after start (one thread at ~250 ms/s during the first
  fling). Native AOT removes it; Kitara is planned AOT-compatible anyway.
- **What is left is outside the app's work:** with AOT, a fling on 2 cores uses about 0.3 of a core in total, mostly the
  compositor's render thread presenting frames (~265 ms/s, of which only ~65 ms/s is Avalonia's measured render pass; the
  rest is ANGLE/D3D11 present). Remaining missed refreshes come from scheduling: other processes on the same 2 cores
  (Logitech Options+ ~1 core, VS Code) delay the render thread. In-app results swing from 27% to 99.7% between runs as the
  owner uses the machine, so only FrameProbe runs with the machine idle count.
- Rendering-mode matrix (in-app, 2 cores, one run each, noisy): ANGLE + WinUI composition (default) and low-latency DXGI
  swap chain were best; redirection surface, software, Vulkan and WGL were worse (software, Vulkan and WGL also do not pace
  to vsync). Raised render-thread priority: no clear effect in-app; to retest with FrameProbe.
- Keyboard jumps (a full new page every frame): 26 row renders and ~22 shapings per frame, UI render ~1.8 ms, ~30 MB/s
  allocated, about 2 GC pauses a second (~10 ms each). Larger gen0 or non-concurrent GC: fewer but longer pauses, no gain.

### Sorting
- **Value pools** (from MusicBee's design): each field keeps its distinct sort keys in order and an int rank per track.
  A tag edit updates only that field, in place: an existing value reuses its rank, a new value is inserted and higher ranks
  shift by one. V1 rebuilt every field's ranks after any edit.
- The natural order sorts one packed 64-bit key per track instead of comparing five rank arrays, and is rebuilt only when
  one of its five fields changes.
- All fields' ranks are built on worker threads right after the first grouped build (~0.9 s at 500k on 4 cores).
- 500k, 4 cores: edit ~1 ms; first sort after a Title edit 30–59 ms; Album Artist edit then sort grouped 91–142 ms; every
  sort after warm-up 48–142 ms. V1: up to 310 ms.

### Screen readers
- **Cells have real screen rectangles** (Windows UIA, checked with UIAutomationClient): `CellPeer` is now a
  `ControlAutomationPeer` owned by its row's proxy control, so it inherits the window and screen conversion (internal in
  Avalonia 12.2) and returns its own rectangle, clipped to the list. It overrides everything the base reads from the owner
  (name, id, parent, children, focus). Cell peers are cached per row (UIA finds siblings by identity) and are created only
  when a client asks, so scrolling without a screen reader pays nothing.
- The strip's own peer reports no children, so row peers keep the list as their parent.
- macOS and Linux: see the ticket. Avalonia's AT-SPI bridge has no Table interface and Orca ignores Avalonia apps until
  upstream PR #22705 lands; Avalonia.Native has no NSAccessibilityTable, so VoiceOver gets flat rows.

---

# V1

Answers the "Track list control" planning ticket in the musicbee-clone repo
(`.scratch/kitara-build/issues/18-track-list-control.md`). The question: can Kitara's own
custom-drawn, virtualised list do everything MusicBee's track list does in Avalonia 12, at the same
density and speed? This code is for measuring only. Do not copy it into Kitara as it stands.

## Run

```
dotnet run -c Release --project prototypes/track-list -- --tracks 100k
```

| Argument | Effect |
|---|---|
| `--tracks N` / `Nk` | library size (default 100k; the toolbar also switches to 1k / 100k / 200k / 500k) |
| `--theme dark` | start in dark theme |
| `--onerender` | draw the whole viewport in one `Render` call instead of one recycled control per row |
| `--nocache` | turn off the shaped-text cache |
| `--baseline` | the old main-window list instead (ListBox + VirtualizingStackPanel), for comparison |
| `--bench <dir>` | run the scripted benchmark, write `bench.txt` and screenshots to `<dir>`, then exit |
| `--a11y` | benchmark with the list focused (accessibility proxies active) |
| `--seconds S` | benchmark length (default 10: half a fling at 3000 px/s, half a random jump every frame) |

The window shows the library (grouped by album) on the left and a 12-track playlist on the right.
The bottom lines print each list's full state after every action, plus the line a screen reader would hear.

Things to try: sort by clicking a column header, reorder columns by dragging a header, resize with a
boundary drag or auto-size with a double-click, and choose columns from the header's right-click menu
(it also has "keep fitted to panel width" and "restore natural order"). Right-click the list to change
grouping. Use the keyboard: arrows, PgUp/PgDn, Home/End, Shift and Ctrl variants, Ctrl+Space, Ctrl+A,
Enter plays, F2 edits, Tab moves between cells while editing. Click a cell slowly a second time to edit it.
Click the stars (half stars work) and the heart. Drag rows to the playlist, and reorder inside the playlist.
Shift+F10 or the Menu key opens the context menu.

## Design measured

- One `TrackGrid` control holds a header bar, a body, two scroll bars and an overlay for the inline editor.
  The control owns input, selection (a bool per track id, plus anchor and focus rows), keyboard
  handling, drag and drop, and the context menus.
- The view (`TrackView`) is an `int[]` of rows: a track id, or `~g` for group header g. A sort builds one
  64-bit key per track from (group ordinal, field rank, natural position) and calls `Array.Sort`.
  Field ranks are the distinct values, sorted once with a culture comparer and cached per library version.
- Rows (default): a ring of about 30 recycled row controls. Row r always uses control `r % pool`, so a row
  keeps its control and its recorded drawing while it stays on screen. Scrolling then only moves controls,
  and only rows that come into view are drawn. Each row control draws its row, takes no pointer input, and
  owns the row's automation peer. The focused row's control takes real keyboard focus, so the platform focus
  event fires.
- Text is drawn with `FormattedText`, which is cached by string, typeface, size, brush and width.

## Owner review, round 1: bugs found and fixed

All were in the row-control mode, which became the default without the smoke test being re-run in it:
- The list was empty at start. The first layout runs at width 0, and a row control was not redrawn when only
  its width changed. Fixed: a width change redraws the row.
- A hover change redrew only the list background, so the gray hover fill stuck on row controls. Fixed: hover
  redraws the old and new rows.
- Switching theme did not redraw the list. Fixed: the theme-change event redraws everything.
- Sorting by Year or Artist while grouped looked like it did nothing, because groups never moved. Fixed (see above).
- "Window not resizable" meant there was no hint: anything resizable must show a resize cursor on hover. The window
  edges hit-test as resize borders, so Windows shows its own arrows. Column boundaries set a left-right cursor, now
  reset when the pointer leaves. The library/playlist divider now sets its cursor explicitly. This session had no
  visible pointer, so the cursors themselves are not verified by screenshot.

## Findings

### Features
Everything in the ticket works in this prototype: a frozen header with horizontal scroll, sorting
(also inside groups), column choice, reorder, resize and fit-to-width, multi-select with full keyboard
navigation, inline tag editing, drag and drop (into a playlist, reordering inside one, and dragging out as file
paths), half-star rating and love cells, the playing-row marker, and the "not yet written to file" marker.
Full-width group headers are trivial in a custom control. None of the open controls can draw them.

Sorting while grouped: an album-level field (Album, Album Artist, Artist, Year, Genre, Date Added) orders the
groups by their best value and then the tracks inside them. A track-level field (Title, #, Time, Rating, Plays…)
keeps the group order and sorts inside each group. Clicking a rating or love cell changes only that track:
selection and focus stay where they were (owner's call).

### Speed (Windows 11, 4 cores via process affinity unless noted, 100k tracks = 110,455 rows with album headers)

| Run | Fling, frames under 16.7 ms | Random jump, frames under 16.7 ms | Drawing per frame, p95 |
|---|---|---|---|
| Row controls in a ring (default), run 1 | 90.0% | 79.9% | 10.5 ms fling (first frames, before the JIT warms up) / 2.0 ms jump |
| Row controls in a ring, run 2 | 82.7% | 91.6% | 10.6 / 2.1 ms |
| ListBox baseline | 96.3% | 65.9% | — |
| One render for the viewport, text cache on | 83% | 73% | — |
| All cores, one render, 100k | 99.7% | — | 8 ms (13 ms without the text cache) |

This machine's frame pacing is noisy: the same build swings by about 10 points between runs. Read the table
as "the ring of row controls is level with the ListBox and better on jumps", not as exact figures.
Spec UI-51 asks for at least 95% of frames on time. The all-cores runs meet it. The 4-core runs fall short
for every design, the baseline included. **This is an open gap.** The owner's bar: 4 cores, and arguably 2, must
scroll smoothly. Not worked on in this prototype. Where the time goes (layout, composition, text shaping,
GC) still has to be measured.

500k tracks, 4 cores: generate 423 ms, grouped build 332 ms, cold sorts up to 310 ms (field ranks being
built), warm sorts 17–78 ms, working set about 500 MB. Spec UI-51 asks for sorts within 300 ms. At 500k
only the first sort on a field after an edit comes near that limit. 100k is well inside it.

### Accessibility (Windows UIA, checked with UIAutomationClient)
- The list is a DataGrid named "Library track list, N rows". Rows are DataItem (group headers are HeaderItem),
  named per UI-49: "Title, Artist, Album, m:ss, N stars[, loved][, playing][, not selected]". Rows support
  selection items and Invoke (play), and the list supports multiple selection.
- Rows have real screen rectangles and come in screen order. The focused row gets native focus events.
- **What Avalonia made hard:**
  - In Avalonia 12.2 a peer that is not attached to a control cannot report bounds: `ToScreenCore` and
    `GetVisualRootCore` are internal and the base returns null. Purely virtual row peers had empty
    rectangles. That is why rows are real (invisible) controls.
  - A control peer caches its bounds and refreshes them only on a bounds change. A peer created after
    layout reads as empty until the row is arranged again, so the prototype nudges it once.
  - The ring makes visual-child order differ from row order. The list peer sorts its children by row index.
  - Cells are still virtual peers with empty rectangles. Giving them bounds needs either a control per cell
    or an Avalonia change that makes `ToScreenCore` overridable.
- macOS (NSAccessibility) and Linux (AT-SPI) were not tested. Linux is the risk the ticket names.

### Other Avalonia notes
- `Panel.Render` is sealed, so the body is a `Control` that hosts its row controls via `VisualChildren`
  and `LogicalChildren`.
- `ContextRequested` did not fire reliably on a custom-drawn control. The menus open on right-button release instead.
- `DragDrop.DoDragDropAsync` with an application-defined format for track ids works for both internal reorder
  and dragging to other lists. External drops arrive as files.
