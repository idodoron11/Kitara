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
  `vswhere.exe` on PATH, from `C:\Program Files (x86)\Microsoft Visual Studio\Installer`). Builds and runs; the publish prints IL2026/IL3050 warnings for the `ReflectionBinding`s in `App.axaml` (compiled bindings would remove them).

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

### FrameProbe results (2026-12-05, same session as MusicBee)
Ticket 22's method and tools (FrameProbe, MblGen, its `run.sh`), median of 3 runs (range in brackets), V2 published with
Native AOT, V1 as built for ticket 18. Logitech Options+ (~1 core) ran throughout, as in ticket 22. MusicBee scored lower than
in ticket 22 (fling 86% vs 95–97% on R4 at 100k), so compare within this table.

| Tracks | Setup | Fling: MusicBee / V2 / V1 (target) | PageDown held: MusicBee / V2 / V1 (backlog V2) |
|---|---|---|---|
| 100k | R4 (0x55) | 86 / **97.5** (96–100) / 70 (≥95) | 97 / **77** (72–95) / 64 (target ≥90; V2 32 ms) |
| 100k | R2 (0x5) | 86 / **99** (92–100) / 72 (≥90) | 99 / 78 (70–97) / 63 (28 ms) |
| 100k | R4E (0xF0000) | 92 / **89** (86–89) / 83 (≥85) | 69, 1.5 s backlog / 78 / 78 (34 ms) |
| 500k | R4 | 92 / **99** (98–99) / 74 (≥95) | 67, 1.5 s backlog / 69 (66–90) / 75 (43 ms) |
| 500k | R2 | 95 / 66 (64–98) / 86 (≥90) | 69, 1.5 s backlog / 55 (40–67) / 71 (84 ms) |
| 500k | R4E | 90 / **88** (87–90) / 84 (≥85) | 33, 1.5 s backlog / 79 / 71 (35 ms) |

- Fling meets UI-51 in 5 of 6 cells; 500k on R2 had one run at 98% and two at 64–66%. V2 without AOT: 94.5% (100k R2),
  89% (500k R4), so AOT is worth a few points.
- PageDown never queues (backlog ≤ 99 ms everywhere; MusicBee queues 1.5 s at 500k and on E-cores) but misses ≥ 90% on R4.
- Sorts: V2 50–130 ms everywhere (MusicBee 78–1,565 ms). Start: V2 0.4 s at 100k, 0.8–1.3 s at 500k.
- `--profile-dump FILE` (new) profiles real input from the first key until the window closes. During FrameProbe PageDown runs
  on R4 at 100k: the key handler (status text included) takes 0.06 ms; frames take ~2.2 ms UI + ~2 ms render; ~30 MB/s
  allocated (text shaping for each new page); 13 gen0 + 13 gen1 + 1 gen2 GCs per 4 s, ~135 ms of pause (~10 ms each). Each
  pause costs about one refresh, which alone caps coverage near 89%. `DOTNET_GCgen0size` made it worse (63–68%).
- The same binary scored 89–96% and, 15 minutes later, 75–78% (app CPU ~0.37 core of 4), so session noise is ~15 points.
- Next lever for PageDown: allocate less per new page (reuse shaped text objects or draw from a glyph cache instead of
  building a text layout per cell), so that a held PageDown causes no gen1 collections.

### In-app bench, V1 vs V2 (2026-12-05, owner off the machine)
Ticket 18's scripted `--bench` (5 s fling at 3000 px/s, then 5 s of a random jump every frame; no real input), same script in
both branches. Pinned from outside at start. 3 interleaved runs per cell, median (range). "%" = frame intervals under 16.7 ms
(+1 ms); "render" = the list's drawing time per frame, p95.

| Tracks | Cores | Fling %: V1 / V2 JIT / V2 AOT | Jump %: V1 / V2 JIT / V2 AOT | Fling render p95 ms | Jump render p95 ms |
|---|---|---|---|---|---|
| 100k | R4 | 92 (63–95) / 96 (82–97) / 94 (88–99) | 89 / 89 / 90 | 9.0 / 0.9 / 0.4 | 1.8 / 1.8 / 2.3 |
| 100k | R2 | 71 (56–76) / 72 (70–77) / 57 (18–59) | 54 / 60 / 51 | 7.6 / 0.9 / 0.4 | 1.7 / 1.7 / 2.7 |
| 100k | R4E | 83 (82–86) / 95 (93–95) / 76 (73–78) | 83 / 86 / 72 | 15.9 / 1.7 / 0.6 | 3.5 / 3.8 / 4.2 |
| 500k | R4 | 85 (66–89) / 96 (84–96) / 76 (61–97) | 78 / 77 / 82 | 7.1 / 0.6 / 0.5 | 1.8 / 2.1 / 2.3 |
| 500k | R2 | 89 (72–91) / 84 (79–96) / 77 (65–97) | 88 / 75 / 80 | 7.3 / 0.7 / 0.4 | 1.8 / 1.8 / 2.2 |
| 500k | R4E | 86 (86–89) / 96 (95–96) / 76 (74–77) | 87 / 85 / 71 | 14.9 / 1.6 / 0.6 | 3.7 / 3.8 / 4.2 |

- The noise-free figure is drawing time: V2 cuts the list's fling drawing 8–25x (p95 7–16 ms → 0.4–1.7 ms). Jump drawing is
  unchanged (~1.8 ms on P-cores), as expected: V2 did not change jumps.
- Frame-interval % stays noisy in-app too (ranges up to 40 points). V2 JIT beats V1 on fling in 4 of 6 cells, clearly on E-cores.
- Unexplained: in-app, the AOT build is consistently worse than JIT on E-cores (76 vs 95–96, tight ranges) and on 100k R2,
  although FrameProbe showed AOT ahead. Not investigated.

### Session 3: less allocation per new page (2026-12-05, commit c0757e3)
- **Session 2's PageDown runs paged through Hebrew text only.** The grouped natural order puts the Hebrew album artists
  first, and every run starts at the top: all of the first ~6,900 tracks have Hebrew titles. Inter has no Hebrew, so each
  cell was shaped with font fallback (~22 `FormattedText`s per page, ~30 MB/s in the AOT build, ~54 MB/s in JIT with `--allocs`).
- **Glyph-table text** (`Draw.GlyphTable` in `TrackGrid.cs`): per typeface, a lazily filled glyph id and advance per
  character for Latin, Greek, Cyrillic and punctuation; a cell becomes one `GlyphRun` (one `GlyphInfo[]`), trimmed with
  an ellipsis like `CharacterEllipsis`, and drawn under a translation so one run serves every row and colour. A string of
  only Hebrew letters and single inner spaces is drawn right to left from the typeface's Hebrew fallback (the one the
  shaper picks). Anything else is still shaped: digits or punctuation in Hebrew, points, other scripts.
  **Trade-off: no kerning.** Pixel diff against the shaped path: letters after a kerning pair ("St|ay", "R|ock", "Y|ear",
  some Hebrew pairs) shift by about 1 px; vertical position, RTL order and the ellipsis match.
- `Draw.Measure` uses the table instead of a `FormattedText`. Text caches keep two generations of 10,000 entries (an
  approximate LRU) instead of clearing at 20,000. Lever 4 (shape ahead in idle time) was not needed.
- Flags: `--shapedtext` restores session 2's text path; `--spin` adds a lowest-priority busy thread (experiment below).
  (Session 4 restored kerning; see below.)
  The bench has a third phase: PageDown every frame through the real key path, from the top.
- In-app allocation, 5 s phases, JIT, `--allocs` (old path → new): jump every frame 52–53 → 5.9 MB/s, gen1 GCs 16–17 → 0;
  PageDown 54–56 → 7.7–7.8 MB/s, gen1 16–17 → 0–1; list drawing p95 ~8 → 0.4 ms.

**FrameProbe, same session** (owner off the machine, MusicBee / V2-old AOT 4a0fb6d / V2-new AOT c0757e3, 3 runs each, median (range)).
MusicBee ran in its Tracks view sorted by Album but *not grouped* (lighter than its grouped view), and its PageDown pages Latin text.

| Tracks | Setup | Fling: MusicBee / V2-old / V2-new | PageDown held: MusicBee / V2-old / V2-new | Max backlog ms: MusicBee / old / new |
|---|---|---|---|---|
| 100k | R4 | 95 / 94 / **100** (93–100) | 100 / 79 (77–83) / **90** (84–97) | 27 / 41 / 86 |
| 100k | R2 | 94 / 60 (58–85) / **97** (93–98) | 100 / 62 (56–69) / 77 (72–78) | 20 / 114 / 80 |
| 100k | R4E | 90 / 92 / **93** | 68 / 80 / 84 (81–87) | 1,537 / 65 / 52 |
| 500k | R4 | 91 / 93 / **97** | 70 / 71 (66–82) / **98** (97–99) | 1,516 / 101 / 59 |
| 500k | R2 | 95 / 94 / **95** (94–96) | 66 / 67 / 72 (68–80) | 1,525 / 98 / 53 |
| 500k | R4E | 92 / 92 / **90** | 33 / 80 / 82 (80–83) | 1,534 / 51 / 96 |

- PageDown improves in all 6 cells; it meets ≥ 90% on R4 at 100k (median 90, range 84–97) and at 500k (98).
  It still misses on 2 cores (77% at 100k, 72% at 500k) and stays at 82–84% on E-cores, where MusicBee queues 1.5 s.
- Fling meets UI-51 in all 6 cells this session, including 500k on R2 (95%; session 2's 66% did not recur, and V2-old
  also got 94% there today).

**In-app bench** (3 interleaved runs per cell, median (range); "%" = frame intervals under 16.7 ms + 1 ms):

| Tracks | Cores | PageDown %: V2-new JIT / AOT / AOT + `--spin` | Jump %: V1 / V2-old / V2-new JIT / AOT / AOT + spin | Jump drawing p95 ms: V1 / V2-old / V2-new |
|---|---|---|---|---|
| 100k | R4 | 72 / 60 / **96** | 64 / 71 / 72 / 55 / **96** | 4.1 / 4.7 / 0.7 |
| 100k | R2 | 70 / 70 / **95** | 67 / 61 / 83 / 70 / **95** | 3.6 / 3.5 / 0.7 |
| 100k | R4E | 83 / 77 / **89** | 65 / 72 / 76 / 78 / **90** | 5.1 / 8.2 / 0.8 |
| 500k | R4 | 78 / 70 / **93** | 67 / 69 / 60 / 72 / **95** | 4.1 / 3.5 / 0.6 |
| 500k | R2 | 76 / 60 / **95** | 69 / 63 / 80 / 65 / **96** | 4.0 / 3.8 / 0.7 |
| 500k | R4E | 82 / 74 / **87** | 68 / 72 / 83 / 72 / **88** | 4.8 / 5.1 / 0.8 |

- Jump and PageDown allocation: V2-old 29–32 MB/s with 8–10 gen1 GCs per 5 s; V2-new 4–8 MB/s with 0–1.
- **Why AOT trailed JIT in-app:** idle wake-up, not work. JIT kept a background compiler thread busy (~400 ms/s); AOT
  is mostly idle between frames and its frame callbacks land at 18–21 ms. One lowest-priority busy thread (`--spin`)
  lifts AOT from 55–79% to 87–96% in every phase and cell, more than any code change. The in-app metric is the frame
  callback interval, so it counts late wake-ups that FrameProbe's presented-frame coverage partly does not.
  Not tested: whether the same wake-up latency causes the remaining FrameProbe misses on R2 and R4E, and what a product
  could do about it without spinning (for example opting out of Windows power throttling).

### Session 4: kerning (2026-12-05)
The owner ruled session 3's missing kerning unacceptable: cell text must look even. Session 4 restores it without
bringing back the allocation.
- **Word-shape cache** (`GlyphTable.Word` in `TrackGrid.cs`): each word (a run between spaces) is shaped once by
  Avalonia's own shaper (`TextShaper.Current.ShapeText`) at the font's design em size. Its glyph ids, advances and x
  offsets are cached in design units, so one entry serves every size. A cell concatenates cached words and table spaces
  into one `GlyphRun`, then trims and draws exactly as in session 3.
  - **Hebrew:** words are shaped right to left with the same Hebrew fallback face, then stored in logical order. Segoe
    UI's Hebrew kerning arrives partly as x offsets, which are kept with their glyph.
  - **Cache:** two generations of 50,000 words, an approximate LRU. Lookups take a span, so a cache hit allocates
    nothing. A word that is not one glyph per character (ligatures, marks) is marked "not simple" and its string is
    shaped whole, as before.
  - **Not handled:** kerning across a space. The checks below found none in Inter or Segoe UI.
  - **Unchanged:** mixed Hebrew/digit or Hebrew/punctuation strings are still shaped whole. The word cache does not
    resolve bidi.
- **Trimming fix** (a session 3 bug): when a cell is cut right after a space, the shaped path keeps that space before
  the ellipsis. Session 3 dropped it, so its "…" sat one space (about 3.6 px) too far left. The screenshots didn't show
  it because none of their cells is cut at a space.
- Flags: `--nokern` restores session 3's table-only advances. `--kerncheck <file>` writes the self-test below and exits.

**Checks against the shaped path (`--shapedtext`):**
- **Screenshots** (`hebrew.png`, `light.png`, `dark.png`, 100k): **0 differing pixels in the list area at any level**,
  Latin and Hebrew. The only differences are in the status line, which prints run timings. Control: `--nokern` differs
  by 5,830 pixels (Hebrew) and 3,970 pixels (Latin).
- **Self-test** (`--kerncheck`, 20k library): every distinct cell, header and group-header string (40,465), at the 3
  faces and sizes the list uses and 5 widths (full, 200, 120, 70, 40 px). That is 606,975 cases, 561,060 of them drawn
  from the table. **0 differ** from the shaped path in total width, or in glyph id, advance or offset in visual order.
  The rest are strings that both paths shape whole.
- **Cache cost:** 500k distinct words (12.8 characters on average) take 2.0 µs each to shape, and the cache holds about
  190 bytes per word. With the 2 × 50,000 cap, it stays under about 19 MB.

**In-app, JIT with `--allocs`, 10 s bench (5 s phases); session 3's build c0757e3 vs session 4, 2 interleaved runs each at 100k and 500k:**

| Phase | Allocation MB/s, old / new | gen1 GCs per 5 s, old / new | List drawing p95 ms, old / new | Whole-string shapings per frame, old / new | Word shapings per frame (new) |
|---|---|---|---|---|---|
| Fling | 1.5–1.6 / 1.5–1.6 | 0 / 0 | 0.6–0.7 / 0.6–0.7 | 0.2 / 0.2 | 1.2 |
| Random jump | 6.0 / 6.0–6.1 | 0 / 0 | 0.7–0.8 / 0.8 | 0.3 / 0.3 | 3.1–3.3 |
| PageDown | 7.8 / 7.7–7.8 | 0–1 / 0–1 | 0.6 / 0.6–0.7 | 1.5–1.7 / 1.5–1.7 | 0.0 |

- No measurable cost: allocation, gen1 collections and drawing time are the same within run-to-run noise. Frame
  coverage was 98–99.7% in both builds, apart from one old-build fling run at 94%.
- A first batch, before x offsets were cached, showed why the self-test matters. Every Hebrew word failed the
  "simple" check, and PageDown went back to about 10 whole-string shapings per frame, 18–22 MB/s and 2–4 gen1 GCs
  per 5 s.
- **Caveat:** the generated library reuses a small vocabulary (about 1,000 distinct words in the visible columns),
  so steady-state word shaping is near zero. A real library has many more distinct words.
  - Worst case: every word on a new page is new, about 26 rows × 6 words.
  - Estimated cost: about 0.3 ms of shaping per frame plus about 1–2 MB/s, from the 2.0 µs and roughly 190 bytes per word above.
  - Not measured in-app.
- No FrameProbe run this session (owner's plan). The follow-up session measures kerning and the 2-core/E-core work
  together in one idle window.

### Session 5: slow wake-ups, and the combined measurement (2026-12-05, commit 9a80081)
Goal: close the remaining PageDown misses on 2 performance cores (R2) and 4 efficiency cores (R4E). Work per frame was
already small (list drawing p95 0.6–0.8 ms), and session 3 had found that a busy thread (`--spin`) lifts AOT in-app.
- **Lever flags** (`Wake.cs`; each is off by default, so one binary serves every A/B):
  - `--hiqos`: process, UI and render threads High QoS.
  - `--prio`: UI, render and tick threads above normal.
  - `--mmcss`: UI and render threads in MMCSS "Games".
  - `--spinscroll`: a lowest-priority busy thread, only while the list scrolls.
  - `--tick US [--tickone]`: while the list scrolls, a lowest-priority thread waits on a high-resolution waitable timer
    every US µs and does nothing else.
  - "While the list scrolls" means up to 300 ms after the last scroll offset change, key or wheel event. The bench prints
    the flags and the process's threads.
- **The frame-tick thread is the render thread.** With WinUI composition, Avalonia's `DwmRenderTimerLoop` thread both
  ticks and renders. So "raise the tick thread" and "raise the render thread" are one lever.
- **Priority, QoS and MMCSS make it worse** (in-app pilot, 100k, R2 / R4E): PageDown 68 / 70% → 26–35 / 48–57%. The render
  thread then burns 550–660 ms/s of CPU instead of 330–410. Above normal it seems to busy-wait on work at normal priority
  that it then starves. Do not raise the render thread in Kitara. This also explains session 1's "no clear effect" for `--rtprio`.
- **Cause (inference):** between frames, the pinned cores fall idle into deep sleep states. Each frame then pays a slow
  wake and cold caches: without help, the render thread needs about twice the CPU for the same frames (e.g. 600 vs
  220–240 ms/s on R2).
  - It is not clock speed: with the timer, the pinned cores' clock is *lower* than without it (`% Processor
    Performance` 80–114 vs 113–139), yet frames are faster.
  - It is not the GPU (Intel UHD 770, 6–9% busy throughout).
  - Not proven: that would need changing the power plan's idle states, which this machine's rules forbid.
- **Timer variants (in-app pilot):**
  - One timer thread per allowed core, each pinned to its core: worse than none.
  - One unpinned thread: works. 100 and 250 µs are the best periods (R2 / R4 98%), 500 µs is close, 1 ms falls off
    on R4 (88%). 250 µs was chosen.

**FrameProbe, same session** (owner off the machine, 3 runs per cell, median (range); order rotated per cell). Apps:
- MusicBee **grouped by Album** (Tracks view);
- V2 session 3 AOT (c0757e3);
- V2 kerning-only AOT (session 5 binary without flags = session 4);
- V2 kerning + `--tick 250 --tickone`;
- V2 kerning + `--spinscroll`.

| Tracks | Setup | PageDown held: MusicBee / s3 / kerning / **kerning + tick** / kerning + spin | Fling: MusicBee / s3 / kerning / **+ tick** / + spin |
|---|---|---|---|---|
| 100k | R4 | 100 / 81 (77–100) / 69 (68–69) / **100** (100–100) / 100 | 94 / 99 / 98 (71–99) / **100** / 100 |
| 100k | R2 | 100 / 60 (58–65) / 75 (70–79) / **98** (98–99) / 88 (86–90) | 97 / 66 (65–94) / 97 / **99** / 90 |
| 100k | R4E | 69, 1.5 s backlog / 82 / 84 (82–85) / **98** (97–98) / 99 | 92 / 92 / 94 / **98** / 99 |
| 500k | R4 | 68, 1.5 s backlog / 94 / 70 (66–98) / **98** (98–98) / 100 | 92 / 98 / 99 / **100** / 99 |
| 500k | R2 | 71, 1.5 s backlog / 40 (38–51) / 78 (76–82) / **99** (99–100) / 91 | 96 / 100 (63–100) / 90 (85–92) / **100** / 91 |
| 500k | R4E | 33, 1.5 s backlog / 84 / 85 (83–87) / **97** (93–98) / 98 | 92 / 92 / 90 (88–90) / **96** (96–99) / 99 |

- **With the timer, PageDown held passes UI-51 in all 6 cells** (97–100% against ≥ 90 / 90 / 85), and so does fling (96–100%).
  - Max backlog with the timer: 26–34 ms.
  - Key latency p95 drops from 53–68 ms (s3 and kerning-only) to 34–57 ms; MusicBee gets 30–40.
  - Sorts: 23–95 ms; MusicBee 62–1,496 ms grouped.
- **Spinning is worse than the timer on 2 cores** (PageDown 88–91%): the busy thread competes for the only two cores.
- **Kerning cost: none visible.**
  - Kerning-only vs session 3, PageDown: 69 vs 81, 75 vs 60, 84 vs 82, 70 vs 94, 78 vs 40, 85 vs 84. No consistent
    direction, inside the session's noise (ranges up to 32 points).
  - Session 4's in-app allocation check found no cost either.
  - Still unmeasured: a real library's larger vocabulary.
- MusicBee grouped performs like ungrouped in session 3. Every MusicBee launch ran grouped.
  - Each launch first copied back the owner's grouped settings file, checked by a screenshot at start; one cell was
    re-run as a check (fling 95–97, PageDown 100).
  - The copy turned out to be unnecessary. A later step-by-step replay showed that MusicBee keeps its grouping through
    the driver's keys, sort clicks and a relaunch.
  - End-of-run screenshots had looked ungrouped only because they showed a page inside one large album group (the
    generated library has albums with hundreds of tracks), so no group header was on screen.
- One launch (session 3 build, 100k R4) lost its latency and sort steps to a script edit mid-run; its fling and PageDown
  runs are complete.

**In-app bench, same session** (AOT and JIT, 3 interleaved runs per cell, median; "%" = frame callbacks under 16.7 ms + 1 ms):

| Tracks | Setup | PageDown %: AOT / AOT + tick / AOT + spin / JIT / JIT + tick | Process CPU in PageDown, ms/s: AOT / + tick / + spin |
|---|---|---|---|
| 100k | R4 | 57 / **95** / 100 / 62 / 96 | 563 / 309 / 1,177 |
| 100k | R2 | 33 / **93** / 97 / 49 / 96 | 624 / 380 / 1,169 |
| 100k | R4E | 64 / **83** / 92 / 71 / 94 | 530 / 443 / 1,177 |
| 500k | R4 | 59 / **95** / 100 / 68 / 95 | 560 / 377 / 1,177 |
| 500k | R2 | 39 / **97** / 95 / 59 / 96 | 623 / 371 / 1,167 |
| 500k | R4E | 62 / **81** / 94 / 67 / 95 | 521 / 430 / 1,170 |

- Fling and random jumps move the same way as PageDown: AOT + tick 78–97% (AOT alone 37–70%).
- **The timer costs no CPU:** the process uses *less* CPU with it (309–443 vs 521–624 ms/s), because each frame's work is
  cheaper on a warm core.
- On E-cores, in-app AOT + tick reaches only 81–83%, against 97–98% in FrameProbe. The in-app metric counts every late
  frame callback; FrameProbe counts presented frames. JIT + tick reaches 94–95% there, because JIT's background
  compiler thread also keeps a core awake.

**For Kitara:**
- Ship the timer: one lowest-priority thread waiting on a high-resolution waitable timer every 250 µs, armed only while
  a list scrolls or animates (keys, wheel, fling), disarmed after 300 ms.
- Not the busy thread, and not raised priority, QoS or MMCSS for the render thread.
- **Side effects:**
  - About 4,000 wake-ups a second while scrolling, none when idle.
  - Power: cores stay in light sleep while scrolling, so package power during a scroll is probably a little higher.
    Not measured, and unmeasured on battery.
  - E-cores: the thread is unpinned and lowest priority, so Windows may run it on any core. It forces nothing onto
    performance cores.
  - Windows API: `CREATE_WAITABLE_TIMER_HIGH_RESOLUTION` needs Windows 10 1803 or later.
- **Open:**
  - Whether macOS and Linux need an equivalent.
  - Whether a machine with a discrete GPU behaves the same; this one is integrated-only.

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
