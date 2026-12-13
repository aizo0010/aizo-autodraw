# AutoDraw made by aizo

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
![.NET 8](https://img.shields.io/badge/.NET-8.0--windows-512BD4)
![Avalonia UI](https://img.shields.io/badge/UI-Avalonia%2011-0D6EFD)

A modern Windows desktop mouse-automation auto-drawing application built with C#, .NET 8, and Avalonia UI—designed for smooth multi-color drawing across games and desktop canvases (Roblox *Free Draw!*, *Spray Paint!*, *Gartic Phone*, *Skribbl.io*, MS Paint, and more).

---

## Features

- **Modern Obsidian Dark UI & Built-In Interactive Help (`v1.5`)** — Draggable custom header, rounded workspace cards, cobalt-blue accents, live quantized image preview, dark pitch-obsidian tooltips on every button/slider/setting, and a **Live Instruction Bar** that explains any hovered control in plain English.
- **Two Drawing Modes: Bot & Biomechanical Realistic Humanize (`v2.2`)**
  - **Bot Mode:** Fast, deterministic strokes for maximum speed and mechanical precision (100% untouched).
  - **Realistic Humanize Mode:** Models natural human hand biomechanics while staying fast (~1.25×–1.55× Bot):
    - **Asymmetric Minimum-Jerk Hover & Fitts's Law Micro-Overshoot:** Smooth wrist-arc travel that accelerates briskly, decelerates gently into the target, and occasionally adds a tiny corrective submovement on long jumps (`Realistic overshoot & follow-through` toggle).
    - **Staircase Fairing & Ornstein-Uhlenbeck Drift:** Smooths 1-px pixel-grid staircases around straight/diagonal segments while preserving crisp corners, layered with continuous low-frequency postural drift and 3-band inharmonic tremor anchored cleanly to exact stroke endpoints.
    - **Two-Thirds Power Law Anticipation & Muscle Momentum:** Looks ahead into upcoming curves so the cursor slows naturally *before* corners, with autocorrelated AR(1) velocity rhythm and length-aware tempo (careful short details vs. sweeping long curves).
    - **Ergonomic Pull Bias, Attention Clustering & Natural Transitions:** Traces outlines first (`Sketch outlines first`), favors comfortable top-left → bottom-right pull strokes within focal clusters, uses tangential pen-down press-in, airborne pen-lift follow-through coast (zero extra ink), and subtle multi-scale eye-glance pauses.
    - **Optional Pure-C# Auto-Canny Sketch Contours:** `5×5` Gaussian + median `sigma = 0.33` edge contour tracing for B&W line-art.
  - **Humanize Strength (`10%–100%`) & Fine-Tuning (`Min Len`, `Jitter`, `Pacing`, `Realistic overshoot & follow-through`):** Set `Jitter = 0.0` for crisp contour-following strokes or `1.0` for natural organic hand drift; tune all parameters directly in the **General** tab when Humanize is active.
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
  - **K-Means++ Quantize + Hex Macro Mode:** Quantizes any image into `2–64` optimal colors using perceptual Redmean color distance, with a one-click **Quick Pick Hex Input Box** button that builds a reliable color-switching macro.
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
