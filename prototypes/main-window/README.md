# PROTOTYPE: main window layout (throwaway, never merged)

Answers the musicbee-clone ticket *Main window layout* (`.scratch/kitara-build/issues/08-main-window-layout.md`):
what should Kitara's main window look like and how should it behave, at the look-and-feel fidelity bar
(MusicBee structure, spacing and colours from the skin tables; Kitara's own icons)?

Fake in-memory data only: no files, no audio, no real cover art (gradients stand in).
Icons are placeholder glyphs; the real build uses Fluent UI System Icons.

## Run

```
dotnet run --project prototypes/main-window -- [--variant A|B|C] [--theme light|dark] [--size 1280x800] [--albums 60]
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
| C | Tabs in the caption bar; player on top (PlayerTopFlat rows); Album Covers layout; tabbed now-playing sidebar; status bar at the bottom | `default-playlists-playing-1280x800` (artwork layout) |

## What Avalonia made hard (so far)

- **Group headers in the track list:** the TreeDataGrid fork has no full-width row. A header row's text is
  clipped to the first column (see variant B, "Alicia R…"). Needs a custom row presenter or an overlay.
- **Window chrome in Avalonia 12:** `CaptionButtons` is gone. With `ExtendClientAreaToDecorationsHint`, Avalonia 12
  draws its own title bar on Windows: by default the window title text (it collides with the caption-bar menu
  button) and a fourth full-screen button. Fixed with the attached property
  `WindowDrawnDecorations.TitleBarDecorations="MinimizeButton, MaximizeButton, CloseButton"`. Checked live on
  Windows 11 at 100 %: the OS buttons draw light on the dark caption bar in both themes, dragging the empty
  caption bar moves the window, double-click maximises, and the client area is exactly 1280x800.
- **Player bar look:** the factory skin's player bar is an OS blur (the desktop shows through). The prototype
  uses a solid colour; Avalonia's transparency hints (Mica/Acrylic) would be Windows 11 only.
- **Fluent defaults fight the MusicBee density:** TreeViewItem, TabItem and ListBoxItem minimum heights,
  rounded hover pills, accent-coloured sliders and fat scrollbars all need restyling.
