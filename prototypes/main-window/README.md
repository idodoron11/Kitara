# PROTOTYPE: main window layout (throwaway, never merged)

Answers the musicbee-clone ticket *Main window layout* (`.scratch/kitara-build/issues/08-main-window-layout.md`):
what should Kitara's main window look like and how should it behave, at the look-and-feel fidelity bar
(MusicBee structure, spacing and colours from the skin tables; Kitara's own icons)?

Fake in-memory data only: no files, no audio, no real cover art (gradients stand in).
Icons are placeholder glyphs; the real build uses Fluent UI System Icons.

## Run

```
dotnet run --project prototypes/main-window -- [--variant A|B|C|D] [--theme light|dark] [--size 1280x800] [--albums 60]
dotnet run --project prototypes/main-window -- --variant D --view albums --open 6   # "Releases" playlist, Albums view, album 6 expanded
dotnet run --project prototypes/main-window -- --shot <dir>    # render every variant x theme to PNG, then exit
```

The window opens at (40, 40) and 1280x800, as in the reference screenshots. A floating bar (not part of the
design) switches variants: **Ctrl+Left / Ctrl+Right**, **Ctrl+T** toggles Kitara Light / Kitara Dark,
**F12** saves a PNG of the window to `bin/.../shots/`.

## Variants

| Key | Layout | Compare with |
|---|---|---|
| A | MusicBee 3.7 factory layout: no navigator; Album Artist filter panel; Album & Tracks with A-Z bar; right sidebar Playing Tracks + Track Information; player bar at the bottom | `default-music-playing-1280x800`, `darkcyan-music-playing-1280x800` |
| B | Navigator tree; column browser Genre / Artist / Album (factory columns) over a grouped track list (TreeDataGrid fork, group headers flattened into rows); same right sidebar; "load 100k rows" button | `default-inbox-playing-1280x800` (track columns) |
| D (default) | The owner's MusicBee arrangement, an A + B mix: navigator; Artist filter panel; "Tracks" = column browser Genre / Artist / Year over a track list grouped by album with **full-width** headers (custom drawn virtualised list, resizable columns); Playing Tracks as a list (# / Title / Love, Find box) + Track Information; flat light player bar. The navigator picks the main-panel view: Music = Tracks (grouped list), playlist "Releases" = Albums (cover grid, tracks expanded in place under the clicked album on a panel tinted from the artwork, notch pointing at it, tracks in columns of 5) | owner's screenshots (2026-12-03) |
| C | Tabs in the caption bar; player on top (PlayerTopFlat rows); Album Covers layout; tabbed now-playing sidebar; status bar at the bottom | `default-playlists-playing-1280x800` (artwork layout) |

## What Avalonia made hard (so far)

- **Covers grid with tracks in place (UI-10 InPlace):** no built-in virtualising wrap panel that can insert a
  full-width element mid-grid. Variant D chunks albums into rows by the available width and puts rows plus the
  expanded panel into one `VirtualizingStackPanel`; the panel is just another item after the selected row.
  Rows are re-chunked on resize. Works, but keyboard navigation across the grid has to be written by hand.
- **Mixed right-to-left text:** Hebrew titles shape and order correctly in `TextBlock` and in `FormattedText`
  (drawn rows) with no extra work; alignment stays left, as in MusicBee.

- **Group headers in the track list:** the TreeDataGrid fork has no full-width row. A header row's text is
  clipped to the first column (see variant B, "Alicia R…"). Variant D solves it with the research's fallback:
  a `ListBox` + `VirtualizingStackPanel` whose rows draw themselves in `Render()` (one `FormattedText` per
  cell) and a header control that resizes columns. Group headers are ordinary rows drawn full width. Not yet
  there: horizontal scrolling, sorting, inline editing, column reorder, accessibility peers per cell.
- **Window chrome in Avalonia 12:** `CaptionButtons` is gone. With `ExtendClientAreaToDecorationsHint`, Avalonia 12
  draws its own title bar on Windows: by default the window title text (it collides with the caption-bar menu
  button) and a fourth full-screen button. Fixed with the attached property
  `WindowDrawnDecorations.TitleBarDecorations="MinimizeButton, MaximizeButton, CloseButton"`. Checked live on
  Windows 11 at 100 %: the OS buttons draw light on the dark caption bar in both themes, dragging the empty
  caption bar moves the window, double-click maximises, and the client area is exactly 1280x800.
  The drawn buttons follow the window's theme variant, so in Kitara Light they came out dark on the dark
  caption bar (owner's report). Fix: the window is always `RequestedThemeVariant="Dark"` and the content sits
  in a `ThemeVariantScope` set to Kitara Light or Dark. Checked live, normal and maximised. This is the same
  shape as the macOS question (dark window appearance, light content).
- **Player bar look:** the reference capture showed a dark blurred player bar, but the owner's live MusicBee
  shows the flat light `PlayerFlat` rows (#C8C8C8 sides, #EBEBEB display panel, #C1C1C1 progress). The blur
  was a capture artefact; Kitara Light now uses the table values.
- **Fluent defaults fight the MusicBee density:** TreeViewItem, TabItem and ListBoxItem minimum heights,
  rounded hover pills, accent-coloured sliders and fat scrollbars all need restyling.
