# AutoDraw made by aizo

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
![.NET 8](https://img.shields.io/badge/.NET-8.0--windows-512BD4)
![Avalonia UI](https://img.shields.io/badge/UI-Avalonia%2011-0D6EFD)

A modern Windows desktop mouse-automation auto-drawing application built with C#, .NET 8, and Avalonia UI—designed for smooth multi-color drawing across games and desktop canvases (Roblox *Free Draw!*, *Spray Paint!*, *Gartic Phone*, *Skribbl.io*, MS Paint, and more).

---

## Features

- **Modern Obsidian Dark UI & Built-In Interactive Help (`v1.5`)** — Draggable custom header, rounded workspace cards, cobalt-blue accents, live quantized image preview, dark pitch-obsidian tooltips on every button/slider/setting, and a **Live Instruction Bar** that explains any hovered control in plain English.
- **Two Drawing Modes: Bot & Humanize**
  - **Bot Mode:** Fast, deterministic strokes for maximum speed and mechanical precision.
  - **Humanize Mode:** Draws with natural curved Bezier travel arcs, subtle organic hand wobble, non-robotic stroke ordering, and smooth human acceleration/deceleration pacing while still staying fast.
  - **Humanize Strength (`10%–100%`):** Tune realism from **Subtle** (`10%–35%`), **Balanced** (`36%–69%`, default `50%`), to **Organic** (`70%–100%`) directly from either the **AutoColor** or **General** tab.
- **Classic Full-Detail Drawing Engine & Anti-Spam Pacing (`v1.6`)**
  - **DFS Connected Default:** Restores classic full-detail `DFS Connected` pixel-by-pixel tracing as the default algorithm (with optional **Fast Fill (Zig-Zag)** and **Edge Outline** modes still available in the dropdown).
  - **Full-Detail Processing Defaults:** `WhiteThreshold = 240`, `SmoothColors = false`, and `MinChunkPixels = 1` preserve fine line art by default (all still adjustable in **AutoColor**).
  - **Classic Smooth Inter-Stroke Lerp & 1000 ms Free Draw Bypass:** Smooth multi-step cursor travel between strokes (or curved Bezier arcs in **Humanize** mode), reliable mouse-down/up settle, and a classic **1000 ms (1s) per-stroke cooldown** when **Free Draw Rate-Limit Bypass** is enabled so Roblox *Free Draw!* never triggers `"You're making lines too fast. Please slow down."`.
  - **Interval (ticks) & Click Delay (ms):** Familiar tick-based step pacing (`10000` ticks = `1.00 ms/step`, `7500` = `0.75 ms/step`) with a live `ms/step` readout and one-click **Speed Presets** in the **General** tab:
    - **Free Draw Classic** — `10000` ticks / `600` ms, Free Draw Bypass ON *(1000 ms/stroke safe, default)*
    - **Free Draw 7500** — `7500` ticks / `600` ms, Free Draw Bypass ON *(1000 ms/stroke safe)*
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
5. Click **Process Image** to preview the quantized result and check stroke counts in the **Layers** tab.
6. Click **Begin Drawing**, drag the transparent alignment overlay over your canvas, and press **Left Shift** to start.

### Hotkeys

| Action | Key |
| --- | --- |
| Start Drawing | `Left Shift` |
| Pause / Resume | `\` (Backslash) |
| Emergency Stop / Cancel | `Left Alt` |

---

## License

Licensed under the [MIT License](LICENSE).
