# PROTOTYPE: main window layout (throwaway, never merged)

Answers the musicbee-clone ticket *Main window layout* (`.scratch/kitara-build/issues/08-main-window-layout.md`):
what should Kitara's main window look like and how should it behave, at the look-and-feel fidelity bar
(MusicBee structure, spacing and colours from the skin tables; Kitara's own icons)?

Fake in-memory data only: no files, no audio, no real cover art (gradients stand in).
Icons are placeholder glyphs; the real build uses Fluent UI System Icons.

## Run

```
dotnet run --project prototypes/main-window -- [--variant F|O|A|B|C|D] [--theme light|dark] [--size 1280x800] [--albums 60]
dotnet run --project prototypes/main-window -- --variant D --view albums --open 6   # "Releases" playlist, Albums view, album 6 expanded
dotnet run --project prototypes/main-window -- --shot <dir>    # render every variant x theme to PNG, then exit
dotnet run --project prototypes/main-window -- --variant F --exercise <dir>   # scripted live changes on the config shell: PNG per step + timings in exercise.txt
```

The window opens at (40, 40) and 1280x800, as in the reference screenshots. A floating bar (not part of the
design) switches variants: **Ctrl+Left / Ctrl+Right**, **Ctrl+T** toggles Kitara Light / Kitara Dark,
**F12** saves a PNG of the window to `bin/.../shots/`, **F9** (or the bar's Arrange button) opens the live
"Arrange panels" editor on the config shell.

## Variants

| Key | Layout | Compare with |
|---|---|---|
| F (default) | **Config-driven shell**, preset "MusicBee factory": built from a `LayoutConfig` (see below). Reproduces A | `default-music-playing-1280x800`, variant A |
| O | **Config-driven shell**, preset "Owner": the same shell and config model with three changes plus views. Reproduces D | owner's screenshots, variant D |
| A | MusicBee 3.7 factory layout: no navigator; Album Artist filter panel; Album & Tracks with A-Z bar; right sidebar Playing Tracks + Track Information; player bar at the bottom | `default-music-playing-1280x800`, `darkcyan-music-playing-1280x800` |
| B | Navigator tree; column browser Genre / Artist / Album (factory columns) over a grouped track list (TreeDataGrid fork, group headers flattened into rows); same right sidebar; "load 100k rows" button | `default-inbox-playing-1280x800` (track columns) |
| D (default) | The owner's MusicBee arrangement, an A + B mix: navigator; Artist filter panel; "Tracks" = column browser Genre / Artist / Year over a track list grouped by album with **full-width** headers (custom drawn virtualised list, resizable columns); Playing Tracks as a list (# / Title / Love, Find box) + Track Information; flat light player bar. The navigator picks the main-panel view: Music = Tracks (grouped list), playlist "Releases" = Albums (cover grid, tracks expanded in place under the clicked album on a panel tinted from the artwork, notch pointing at it, tracks in columns of 5) | owner's screenshots (2026-12-03) |
| C | Tabs in the caption bar; player on top (PlayerTopFlat rows); Album Covers layout; tabbed now-playing sidebar; status bar at the bottom | `default-playlists-playing-1280x800` (artwork layout) |

## Config-driven shell (variants F and O)

Code in `Layout/`. One window built from MusicBee's layout model (spec ui.md UI-21), three levels:

1. **Panel arrangement (global):** 9 regions (header bar, top panel, left sidebar, left main, main, right main,
   right sidebar, bottom panel, floating; MusicBee's compact-player and two now-playing regions are left out), each
   an ordered list of `(panel, state)`, panels numbered as MusicBee numbers them, state shown / hidden / disabled.
   `LayoutConfig.Serialize()` writes the MusicBee form, one `LC_<Region>` line of `panel,state,0` entries.
2. **Per tab:** hide the left sidebar (`HideLeftPanel`), node, thumbnail-browser field.
3. **Per node:** a view (layout, group by album) plus overrides that only hide (column browser, thumbnail browser,
   side and main-side regions).

Presets: `LayoutConfig.Factory()` (factory `LC_*` lists, six tabs all hiding the navigator, Music in Album and
Tracks) and `LayoutConfig.Owner()` (navigator shown, column browser added above the main content, thumbnail field
Artist, Music in grouped Track Details, Releases in Album Covers, Playing Tracks as a list, A-Z bar hidden).

`LayoutShell.Build()` turns the config into: header (caption row + tab row; the caption row is its own piece so the
macOS ticket can drop it), top and bottom stacks, one `Grid` of up to five columns with `GridSplitter`s, rows per
panel inside each column, and one `Window` per floating panel. `PanelFactory` caches panel instances; a rebuild
detaches and re-parents them. Selection lives in `LibraryState`, outside the panels.

Live changes: the **Arrange panels** window (F9; also the panel-layout button in the tab row and the main menu),
the main menu's show/hide list, and right-click on any panel header (hide, dock to a region or floating).

### Findings (exercise run, Windows 11, 1280x800, Debug build)

- **Both looks come from one model.** F matches variant A and O matches variant D at the same size, in both themes
  (`--shot`). The only layout rule the model did not give for free: MusicBee draws the main content's header at
  the top of the main panel, above the column browser, and folds an A-Z bar directly above the content into that
  header. The shell does both; anything else in the region gets its own row.
- **Rebuild is cheap enough to be the only mechanism.** Every change (show / hide / move / reorder, tab, node,
  preset) rebuilds the whole window: median 23 ms with cached panels and 35 ms when every panel is recreated
  (build + measure/arrange, 60 albums); with ~90k tracks in the grouped list 36 ms vs 45 ms. First build ~90 ms.
  No diffing needed.
- **Selection survives everything** (thumbnail pick, column-browser pick, node, tab, preset switch, recreate mode)
  because it lives in `LibraryState` and each panel re-reads it when attached. Caching panels also keeps scroll
  positions and track-list row selection, which recreate mode loses (not in the shared state).
- **Re-parenting works with one rule:** detach a control from its old parent before adding it elsewhere
  (`PanelFactory.Detach`), including a floating window's `Content`. A `TreeView`'s selection must be re-applied
  after load (posted at `Loaded` priority), the same gotcha as before.
- **Splitter sizes:** stored back into the config on `DragCompleted` (side-region widths; per-panel heights,
  star rows keep their pixel height as the weight). They survive rebuilds and theme switches in code; not yet
  checked by dragging live. These are UI state, not preferences.
- **Floating panels:** a plain owned `Window` per panel works (follows the theme variant, closes back to Hidden).
  The shell's own styles (navigator rows) do not reach another window, so a real build needs panel styles at the
  application level.
- **Dock library (wieslawsoltes/Dock) not tried.** A plain `Grid` covered regions, ordering, show/hide, floating
  and splitters in ~640 lines (model, state and shell; the panel factory over existing parts is another ~480). What it does not do: drag a panel header onto a drop target, and
  MusicBee's "panel tab" docking target (panels tabbed together in one slot). That is where Dock would earn its
  cost; the region model would then become its layout serialisation.
- **Not modelled:** compact-player and now-playing regions, the panels header bar (4), spacers, the meaning of the
  third `LC_` field, layout lock, minimise / auto-open, and MusicBee's "Arrange Panels" dialog design (the editor
  here is a test harness, not a proposal).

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
