# AutoDraw made by aizo

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
![.NET 8](https://img.shields.io/badge/.NET-8.0--windows-512BD4)
![Avalonia UI](https://img.shields.io/badge/UI-Avalonia%2011-0D6EFD)

A modern Windows desktop mouse-automation auto-drawing application built with C#, .NET 8, and Avalonia UI—designed for smooth multi-color drawing across games and desktop canvases (Roblox *Free Draw!*, *Spray Paint!*, *Gartic Phone*, *Skribbl.io*, MS Paint, and more).

---

## Features

- **Modern Obsidian Dark UI & Built-In Interactive Help (`v1.5`)** — Draggable custom header, rounded workspace cards, cobalt-blue accents, live quantized image preview, dark pitch-obsidian tooltips on every button/slider/setting, and a **Live Instruction Bar** that explains any hovered control in plain English.
- **Zero `Pt 1/1` & `Pt 2/2` Crumb Spam + Proportional Whole-Head Zones (`v2.9`)**
  - **Brush-Radius Skeleton Coverage & Micro-Fragment Pruning (3×–5× Fewer Strokes):** Stamps a realistic circular brush footprint around every thin-line centerline and merges/prunes redundant 1–2 px side-edge crumbs along 3–4 px strokes while keeping genuinely isolated eye pupils/dots (`>= 4 px` clear) intact and preserving `>= 96%` Bot-quality visual parity.
  - **Scale-Adaptive Whole-Head Zones (`110–240 px`) & Outer-Shape-First Start:** Scales anatomical zone size proportionally to foreground dimensions so full heads and faces stay intact inside Zone 1 on large `600+ px` canvases instead of being sliced in half, and draws long outer structural contours strictly first inside every zone before interior eyes/mouths and tiny accents.
  - **Polished `Pin Start` Preview UX:** Toggling `Pin Start` guides you directly in the status bar with a crosshair cursor and locks a high-contrast cobalt **`START`** crosshair badge onto the preview immediately on click.
- **Smart Head/Focal-First Auto Anchor & 1-Click Preview Start Pin (`v2.8`)**
  - **24×24 Density + Detail Focal Detector:** Replaces blind top-percentage anchoring with a smoothed stroke-density & turning-energy grid + main-mass weighting, naturally starting on the **head/face/focal core** even on dynamic action poses with raised arms, weapons, or wings — and prioritizing the main foreground character before smaller background figures.
  - **1-Click Preview Start Pin (`Pin Start` / `Ctrl+Click` + `Auto Start`):** Click directly on a character's face or any spot on the preview image to drop a cobalt **Start** crosshair pin and force Humanize Mode to grow outward contiguously from that exact spot (click **Auto Start** or right-click to return to auto detection).
  - **Line-of-Action Gesture Opener:** When enabled, sketches a cohesive head-zone anchor + PCA **Line-of-Action** spine through the main figure instead of isolated floating twigs.
- **Connected Form-by-Form Artist Choreography & 3×–5× Speedup (`v2.7`)**
  - **Upper-Center Focal Start & Contiguous Outward Growth:** Groups touching strokes into anatomical zones, anchors to the upper-center focal form (e.g., head/face/upper silhouette — never random bottom corners), and grows outward continuously zone-by-zone with local **Big → Small** ordering inside each zone.
  - **3×–5× Faster Continuous Sharp-Corner Sweeps & Single-Pass Thin Pencil Lines:** Breaks Catmull-Rom spline continuity at sharp corners (`> 35°`) for `0.000 px` vertex sharpness *without* lifting the pen, and traces thin 1–4 px pencil lines in a single centerline pass while keeping solid dark regions 100% filled (zero quality loss).
  - **Fast Intra-Zone Hops & Bounded Brush Switching:** Uses snappy wrist hops within the same zone, reserves natural eye-glance pauses for zone transitions, and coalesces multi-zone Auto Brush Size switches cleanly.
- **Smart Pencil Sketch Processing & Live Preview (`v2.6`)**
  - **Adaptive Sketch (Pencil) Mode:** Uses 2D integral-image paper normalization + local adaptive thresholding to capture faint pencil lines and subtle shading while keeping solid dark areas 100% solid and white paper clean, with **1-px Dust Denoising** and one-click **Auto-Otsu** threshold tuning.
  - **Photo to Lineart (XDoG) & Downscale Sketch Sharpening:** Convert full photos into crisp ink outlines via separable Gaussian XDoG, and keep thin 1-px pencil strokes sharp when downscaling (`Fit 300px` / resize slider) with a light 3×3 unsharp mask.
  - **2-Tone Pencil Depth:** Splits light vs. bold pencil strokes when Auto Transparency is active — drawing faint graphite under-lines first and bold dark ink solid on top.
  - **White Paper + 25% Ghost Preview & 120 ms Live Refresh:** Toggle between crisp **White Paper** graphite preview and tier-colored preview, overlay the original reference at **25% Ghost** opacity to verify every detail, and watch the preview update live (~120 ms debounced) as you drag sliders or switch modes.
- **Two Drawing Modes: Bot & Pixel-Faithful Artist Humanize (`v2.5`)**
  - **Bot Mode:** Fast, deterministic strokes for maximum speed and mechanical precision (100% untouched).
  - **Pixel-Faithful Artist Mode — Bot-Quality Humanize Parity (`v2.5`):** Default **`Exact Speedpaint (Bot Quality)`** mode delivers Bot-grade pixel fidelity while drawing in genuine human artist order and motion:
    - **Sub-Pixel CSI Fidelity (`0.35–0.60 px`) & `35°` Sharp Corner Preservation:** Tight Ramer-Douglas-Peucker simplification and dense `1.0–1.25 px` Catmull-Rom resampling remove 1-px staircases while keeping anime tips, eyes, hair spikes, and sharp vertices razor-sharp (`<= 0.75 px`), with zero drift on micro-details (`< 20 px`).
    - **Exact Perimeter-First + Diagonal Marker Fills (Zero White Seams):** Traces each quantized color layer's exact 1-px perimeter contour before sweeping diagonal marker fills strictly clamped inside the mask — zero white halos between adjacent color regions, zero hollow dark areas, and zero dropped 1–2 px eye dots.
    - **Full B&W Solid-Area Fidelity:** Monochrome `Exact Speedpaint` uses the exact same `ScanMask` coverage as Bot Mode (with **Artist Lineart** and **Shaded Sketch** available as stylized outline/cross-hatched modes).
  - **Auto Brush Thickness (Size) & Auto Transparency (Opacity) (`v2.4`):**
    - **One-Click Box Pickers & Test Buttons:** Pick your game/app's Brush Size and Transparency boxes directly from the screen (same reliable Win32 hardware typing macro as Hex color switching), with instant **Test** buttons.
    - **Calibrated App Presets:** Out-of-the-box **Roblox *Free Draw!* (`0.05–2.00` thickness, `0–95%` transparency where `0` = solid, `28 px/unit`)** and **Art App (`1–100 px`, Opacity `100–5` for Krita/Photoshop/CSP)** plus full **Custom** tuning.
    - **Per-Tier Line Weight & Brush-Aware Marker Fills:** Automatically switches between thick **`0.50`** core marker fills (with safe radius erosion and **`0.20`** narrow-pocket fallback so thick fills never bleed past outlines), bold **`0.25`** Tier 1 Macro silhouettes, **`0.20`** Tier 2 lineart, crisp **`0.10`** Tier 3 micro-details, translucent **`0.12` / `55%`** cross-hatching, and faint **`0.15` / `75%`** gesture underdrawing — state-cached across layers so only 3–6 switches happen per drawing, restoring normal pen size & solid opacity when finished.
  - **Artist-Grade Humanize Mode (`Artist Lineart`, `Shaded Sketch`, `Speedpaint Color`):** Draws like a real digital artist while staying fast and Free Draw safe:
    - **Centerline Skeleton / XDoG / Auto-Canny Lineart Extraction:** Zhang-Suen topological thinning collapses thick black ink lines into single confident centerline strokes (never hollow double outlines), with optional **XDoG** tonal ink extraction and **Auto-Canny** contours.
    - **CSI (C-S-I) Smooth Curve Fitting:** Merges tangent-aligned segments (`dot > 0.80`), splits only at true geometric corners (`> 45°`), simplifies via Ramer-Douglas-Peucker, resamples along centripetal Catmull-Rom splines, and applies tier-aware Ornstein-Uhlenbeck hand drift.
    - **3-Tier Big-to-Small Artist Choreographer:** Blocks in major outer contours first (**Tier 1 Macro Structure**), works through spatially clustered medium regions (**Tier 2 Secondary Regions** with right-handed ergonomic pull bias), and finishes fine interior details (**Tier 3 Micro Detail**) — with optional **Loose Gesture Opener** arcs and **Undo Realism % (`0–10%`)** `Ctrl+Z` artist redraws.
    - **Diagonal Marker Fills & Tonal Cross-Hatching:** Fills color regions with angled sweeping diagonal zig-zag strokes (`35°–55°`) instead of robotic horizontal scanlines, and layers multi-angle cross-hatching (`Hatch Density 1–5`) in **Shaded Sketch** mode while leaving highlights clean.
    - **Single-Layer vs. Multi-Layer Speedpaint Workflow & Perceptual CIELAB Quantization:** Uses CIE Lab perceptual color matching for richer color layers. **Single Layer** paints diagonal color fills first and finishes with crisp dark CSI lineart on top; **Multi-Layer** draws global CSI lineart first so you can color on a layer below.
    - **Biomechanical Motion & Tier Color-Coded Plan Preview:** Minimum-jerk hover arcs, Fitts's Law micro-overshoot, Two-Thirds Power Law corner anticipation, natural region/tier transition pauses, and a color-coded **Process Image** plan preview with accurate ETA.
  - **Humanize Strength (`10%–100%`) & Fine-Tuning (`Style`, `Line Extractor`, `Canvas Mode`, `Diagonal Marker Fill`, `Loose Gesture Opener`, `Hatch Density`, `Undo %`, `Min Len`, `Jitter`, `Pacing`):** Configure quick Style & Canvas Mode right in **AutoColor**, or dial in every artist control in the **General** tab.
- **Auto-Save Settings, Profiles, Custom Hotkeys & Update Check (`v2.0`)**
  - **Auto-Saved Settings & Named Profiles:** Automatically saves all settings (mode, timing, stitching, background skip, hotkeys, Hex macro, and swatches) across restarts, plus built-in & custom **Config Profiles** (*Free Draw Full Color*, *Free Draw Sketch*, *MS Paint Turbo*).
  - **Upgraded Live Progress HUD & Skip-Layer Hotkey:** Displays a non-activating live progress bar, overall `%`, real-time remaining ETA (`48% · ~4m 15s left`), and a **Skip Current Layer** hotkey (`]` by default) to jump straight to the next color mid-draw.
  - **Per-Layer ETA, Hide Tiny Layers, Merge Similar Colors & Resume:** See exact estimated draw time for each layer in the **Layers** tab, uncheck tiny `<30 px` noise layers in one click, merge nearly identical color shades, and click **Resume** to pick up where an interrupted draw stopped.
  - **One-Click `Fit 300px` Resize:** Instantly scales oversized images to the 300 px sweet spot for fast, crisp Roblox *Free Draw!* artwork.
  - **Custom Hotkeys & Quiet GitHub Update Check:** Click any hotkey in **General → Custom Hotkeys** to rebind Start, Pause, Stop, or Skip Layer, and get a subtle title-bar badge when a newer release is posted on GitHub.
- **Lossless Auto-Skip Border Background (`v1.9`)**
  - **Border Flood-Fill Background Removal:** Automatically detects solid paper or backdrop colors from the outer image edges (gray, cream, off-white, or colored backgrounds) and flood-fills **only outside the artwork contour** — keeping white/light highlights inside your drawing 100% intact and dedicating all K-Means colors strictly to the artwork itself (full-bleed photos/gradients are automatically left untouched).
  - **Bg Tolerance (`5–60`, default `22`):** Adjustable directly in **AutoColor → Optimization & Speed** to handle paper grain or JPEG shading around outer edges.
- **Lossless Short-Stroke Stitching, Wall-Clock Pacing & Live ETA (`v1.8`)**
  - **Smart Stitch Tiny Strokes (Lossless):** Combines 8-neighbor orthogonal-first DFS, lossless same-color retrace bridging, and micro-gap stitching (`Stitch Gap (px)` `0–4`, default `2`) to merge fractured 1–20 pt fragments into smooth strokes — **5×–10× faster** with the same crisp DFS visual quality and zero blank-canvas streaks.
  - **Wall-Clock Free Draw Pacing & Adaptive Lerp:** Subtracts active stroke draw time from the 1s Roblox *Free Draw!* rate window (keeping a safe `220 ms` post-`LeftUp` floor) and adapts cursor travel speed to hop distance so short jumps stay snappy without triggering speed warnings.
  - **Live Estimated Draw Time (ETA):** Shows realistic estimated draw time (`~Xm Ys est.`) right after clicking **Process Image** and when previewing individual color layers.
- **Classic Full-Detail Drawing Engine & Anti-Spam Pacing**
  - **DFS Connected Default:** Uses full-detail `DFS Connected` pixel-by-pixel tracing as the default algorithm (with optional **Fast Fill (Zig-Zag)** and **Edge Outline** modes still available in the dropdown).
  - **Full-Detail Processing Defaults:** `WhiteThreshold = 240`, `SmoothColors = false`, and `MinChunkPixels = 1` preserve fine line art by default (all still adjustable in **AutoColor**).
  - **Interval (ticks) & Click Delay (ms):** Familiar tick-based step pacing (`10000` ticks = `1.00 ms/step`, `7500` = `0.75 ms/step`) with a live `ms/step` readout and one-click **Speed Presets** in the **General** tab:
    - **Free Draw Classic** — `10000` ticks / `600` ms, Free Draw Bypass ON *(safe 1s/stroke wall-clock pacing, default)*
    - **Free Draw 7500** — `7500` ticks / `600` ms, Free Draw Bypass ON *(safe 1s/stroke wall-clock pacing)*
    - **Turbo / Paint** — `2500` ticks / `50` ms, Free Draw Bypass OFF *(full speed for MS Paint, Gartic Phone, etc.)*
- **Built-In Auto-Color Engine**
  - **Palette Swatches Mode:** Click **Pick Swatches from Screen** and click color buttons directly in your game to capture exact screen coordinates and RGB colors via Win32 `GetPixel`. Save and reload `.json` palettes anytime.
  - **K-Means++ Quantize + Hex Macro Mode:** Quantizes any image into `2–64` optimal colors using perceptual CIE Lab color distance, with a one-click **Quick Pick Hex Input Box** button that builds a reliable color-switching macro.
  - **Manual Pause Option:** Pause automatically between color layers if you prefer switching colors yourself.
- **Layers & Optional Stroke Optimization**
  - **Optional Fast Fill (Zig-Zag) & Edge Outline:** Switch algorithms anytime in **General**, or enable optional 3×3 speckle denoising and white-threshold skipping in **AutoColor**.
  - **Layers Tab:** Toggle individual color layers, view pixel + stroke counts, and preview single layers before drawing.
- **Native Win32 Hardware Input & Non-Activating HUD**
  - Pure 64-bit Win32 `SendInput` for both virtual-desktop mouse strokes and hardware scan-code keyboard input (ensuring Hex color fields in games accept typed colors reliably).
  - Non-activating, click-through status HUD (`WS_EX_NOACTIVATE | WS_EX_TRANSPARENT`) that never steals focus from your game while drawing.

---

## Build & Run (Windows)

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0):

```powershell
git clone https://github.com/aizo0010/aizo-autodraw.git
cd aizo-autodraw
dotnet build AizoAutoDraw.csproj -c Release
```

Run the built executable:
```text
bin\Release\net8.0-windows\AizoAutoDraw.exe
```

---

## Usage

1. Click **Open** (or press `Ctrl+V`) to load an image and resize it to fit your target canvas.
2. Choose your **Drawing Mode** (**Bot** for fast deterministic strokes, or **Humanize** for natural curved strokes & human pacing — adjust **Humanize Strength** between `10%` and `100%` if using Humanize). The selector is synchronized across both the **AutoColor** and **General** tabs.
3. *(Optional)* In the **General** tab, pick a **Speed Preset** (**Free Draw Classic** `10000 / 600`, **Free Draw 7500** `7500 / 600`, or **Turbo / Paint** `2500 / 50`) or fine-tune **Draw Algorithm**, **Interval (ticks)**, and **Click Delay (ms)** directly.
4. In the **AutoColor** tab:
   - **Clickable palette games:** Select **Palette Swatches (Click Colors)** → click **Pick Swatches from Screen** → left-click each color button → right-click to stop.
   - **Hex color box games (e.g. Roblox *Free Draw!*):** Select **K-Means Quantize (Hex / Actions)** → adjust color count → click **Quick Pick Hex Input Box** → left-click the game's Hex text box.
5. Click **Process Image** to preview the quantized result, check stroke counts + **estimated draw time (ETA)**, and inspect layers in the **Layers** tab.
6. Click **Begin Drawing**, drag the transparent alignment overlay over your canvas, and press **Left Shift** to start.

### Hotkeys

| Action | Default Key (Customizable in General) |
| --- | --- |
| Start Drawing | `Left Shift` |
| Pause / Resume | `\` (Backslash) |
| Skip Current Layer | `]` (Right Bracket) |
| Emergency Stop / Cancel | `Left Alt` |

---

## License

Licensed under the [MIT License](LICENSE).
