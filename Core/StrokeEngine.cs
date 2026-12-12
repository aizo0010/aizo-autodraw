using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using SharpHook;
using SharpHook.Native;
using SkiaSharp;

namespace AizoAutoDraw.Core;

public enum DrawAlgorithm
{
    FastFillZigZag = 0,
    DfsConnected = 1,
    EdgeOutline = 2
}

public class DrawSettings
{
    public DrawAlgorithm Algorithm { get; set; } = DrawAlgorithm.FastFillZigZag;
    public double StepDelayMs { get; set; } = 0.8;
    public int StrokeGapMs { get; set; } = 30;
    public int MinChunkPixels { get; set; } = 12;
    public int ScanlineStep { get; set; } = 2;
    public bool FreeDrawBypass { get; set; } = true;
    public int ColorSwitchDelayMs { get; set; } = 250;
    public bool PauseBetweenLayers { get; set; } = false;
}

public static class StrokeEngine
{
    public static volatile bool IsRunning;
    public static volatile bool IsPaused;
    private static volatile bool _haltRequested;

    public static void Halt()
    {
        _haltRequested = true;
        IsPaused = false;
    }

    public static unsafe byte[,] ScanMask(SKBitmap bitmap, bool isColorMask)
    {
        int width = bitmap.Width;
        int height = bitmap.Height;
        var mask = new byte[width, height];
        byte* ptr = (byte*)bitmap.GetPixels().ToPointer();

        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int off = (y * width + x) * 4;
            byte b = ptr[off];
            byte g = ptr[off + 1];
            byte r = ptr[off + 2];
            byte a = ptr[off + 3];

            bool active = isColorMask
                ? a >= 128
                : (a >= 128 && (r + g + b) < 381); // avg < 127
            mask[x, y] = active ? (byte)1 : (byte)0;
        }

        return mask;
    }

    private sealed class ScanChain
    {
        public int LastY;
        public int X1;
        public int X2;
        public bool GoRight;
        public int CoveredSpan;
        public List<Vector2> Points = new();
    }

    public static List<List<Vector2>> GenerateScanlineStrokes(byte[,] mask, int step = 2, int minPixels = 12)
    {
        int width = mask.GetLength(0);
        int height = mask.GetLength(1);
        step = Math.Clamp(step, 1, 6);
        minPixels = Math.Max(1, minPixels);

        var activeChains = new List<ScanChain>();
        var finishedChains = new List<ScanChain>();

        static void AppendRunPoints(List<Vector2> pts, int y, int x1, int x2, bool goRight)
        {
            const int sampleStep = 3;
            if (goRight)
            {
                for (int x = x1; x < x2; x += sampleStep)
                    pts.Add(new Vector2(x, y));
                pts.Add(new Vector2(x2, y));
            }
            else
            {
                for (int x = x2; x > x1; x -= sampleStep)
                    pts.Add(new Vector2(x, y));
                pts.Add(new Vector2(x1, y));
            }
        }

        for (int y = 0; y < height; y += step)
        {
            int yBandEnd = Math.Min(height - 1, y + step - 1);
            var runs = new List<(int x1, int x2)>();

            int x = 0;
            while (x < width)
            {
                bool active = false;
                for (int ry = y; ry <= yBandEnd; ry++)
                {
                    if (mask[x, ry] == 1) { active = true; break; }
                }

                if (!active)
                {
                    x++;
                    continue;
                }

                int startX = x;
                while (x + 1 < width)
                {
                    bool nextPixelActive = false;
                    for (int ry = y; ry <= yBandEnd; ry++)
                    {
                        if (mask[x + 1, ry] == 1) { nextPixelActive = true; break; }
                    }
                    if (!nextPixelActive) break;
                    x++;
                }

                runs.Add((startX, x));
                x++;
            }

            var usedChains = new HashSet<int>();
            var nextActive = new List<ScanChain>();

            foreach (var run in runs)
            {
                int bestIdx = -1;
                double bestScore = double.MaxValue;
                double runCenter = (run.x1 + run.x2) * 0.5;

                for (int c = 0; c < activeChains.Count; c++)
                {
                    if (usedChains.Contains(c)) continue;
                    var chain = activeChains[c];
                    if (chain.LastY != y - step) continue;

                    if (run.x1 <= chain.X2 + 2 && run.x2 >= chain.X1 - 2)
                    {
                        double score = Math.Abs(runCenter - (chain.X1 + chain.X2) * 0.5);
                        if (score < bestScore)
                        {
                            bestScore = score;
                            bestIdx = c;
                        }
                    }
                }

                int runLen = run.x2 - run.x1 + 1;

                if (bestIdx >= 0)
                {
                    usedChains.Add(bestIdx);
                    var chain = activeChains[bestIdx];
                    AppendRunPoints(chain.Points, y, run.x1, run.x2, chain.GoRight);
                    chain.LastY = y;
                    chain.X1 = run.x1;
                    chain.X2 = run.x2;
                    chain.GoRight = !chain.GoRight;
                    chain.CoveredSpan += runLen * step;
                    nextActive.Add(chain);
                }
                else
                {
                    var chain = new ScanChain
                    {
                        LastY = y,
                        X1 = run.x1,
                        X2 = run.x2,
                        GoRight = false,
                        CoveredSpan = runLen * step
                    };
                    AppendRunPoints(chain.Points, y, run.x1, run.x2, goRight: true);
                    nextActive.Add(chain);
                }
            }

            for (int c = 0; c < activeChains.Count; c++)
            {
                if (!usedChains.Contains(c))
                    finishedChains.Add(activeChains[c]);
            }

            activeChains = nextActive;
        }

        finishedChains.AddRange(activeChains);

        var strokes = finishedChains
            .Where(c => c.CoveredSpan >= minPixels && c.Points.Count > 0)
            .Select(c => c.Points)
            .ToList();

        return OrderStrokesNearestNeighbor(strokes);
    }

    public static List<List<Vector2>> GenerateDfsStrokes(byte[,] sourceMask, int minChunkPixels = 12, bool edgeOnly = false)
    {
        int width = sourceMask.GetLength(0);
        int height = sourceMask.GetLength(1);
        byte[,] mask = (byte[,])sourceMask.Clone();

        if (edgeOnly)
        {
            byte[,] edges = new byte[width, height];
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                if (mask[x, y] != 1) continue;
                bool border = x == 0 || y == 0 || x == width - 1 || y == height - 1 ||
                              mask[x - 1, y] == 0 || mask[x + 1, y] == 0 ||
                              mask[x, y - 1] == 0 || mask[x, y + 1] == 0;
                if (border) edges[x, y] = 1;
            }
            mask = edges;
        }

        int[] dx = { 1, 0, -1, 0, 1, -1, -1, 1 };
        int[] dy = { 0, 1, 0, -1, 1, 1, -1, -1 };

        // Connected component filter to drop tiny speckles first
        byte[,] visited = new byte[width, height];
        var chunks = new List<List<(int x, int y)>>();
        var queue = new Queue<(int x, int y)>();

        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (mask[x, y] != 1 || visited[x, y] != 0) continue;
            var comp = new List<(int x, int y)>();
            visited[x, y] = 1;
            queue.Enqueue((x, y));

            while (queue.Count > 0)
            {
                var (cx, cy) = queue.Dequeue();
                comp.Add((cx, cy));
                for (int d = 0; d < 8; d++)
                {
                    int nx = cx + dx[d], ny = cy + dy[d];
                    if (nx < 0 || nx >= width || ny < 0 || ny >= height) continue;
                    if (mask[nx, ny] == 1 && visited[nx, ny] == 0)
                    {
                        visited[nx, ny] = 1;
                        queue.Enqueue((nx, ny));
                    }
                }
            }

            if (comp.Count >= minChunkPixels)
                chunks.Add(comp);
        }

        // Greedy chain traversal within each chunk
        var strokes = new List<List<Vector2>>();
        byte[,] drawn = new byte[width, height];

        foreach (var comp in chunks)
        {
            foreach (var (sx, sy) in comp)
            {
                if (drawn[sx, sy] != 0) continue;
                var path = new List<Vector2>();
                int cx = sx, cy = sy;
                drawn[cx, cy] = 1;
                path.Add(new Vector2(cx, cy));

                while (true)
                {
                    bool moved = false;
                    for (int d = 0; d < 8; d++)
                    {
                        int nx = cx + dx[d], ny = cy + dy[d];
                        if (nx < 0 || nx >= width || ny < 0 || ny >= height) continue;
                        if (mask[nx, ny] == 1 && drawn[nx, ny] == 0)
                        {
                            drawn[nx, ny] = 1;
                            cx = nx;
                            cy = ny;
                            path.Add(new Vector2(cx, cy));
                            moved = true;
                            break;
                        }
                    }
                    if (!moved) break;
                }

                if (path.Count >= Math.Min(3, Math.Max(1, minChunkPixels)))
                    strokes.Add(SimplifyStroke(path, maxStep: 3));
            }
        }

        return OrderStrokesNearestNeighbor(strokes);
    }

    public static List<List<Vector2>> BuildStrokes(
        SKBitmap maskBitmap,
        bool isColorMask,
        DrawAlgorithm algo,
        int minChunkPixels,
        int scanlineStep)
    {
        byte[,] mask = ScanMask(maskBitmap, isColorMask);
        return algo switch
        {
            DrawAlgorithm.FastFillZigZag => GenerateScanlineStrokes(mask, scanlineStep, minChunkPixels),
            DrawAlgorithm.EdgeOutline => GenerateDfsStrokes(mask, minChunkPixels, edgeOnly: true),
            _ => GenerateDfsStrokes(mask, minChunkPixels, edgeOnly: false)
        };
    }

    public static int EstimateStrokeCount(
        SKBitmap maskBitmap,
        bool isColorMask,
        DrawAlgorithm algo,
        int minChunkPixels,
        int scanlineStep) =>
        BuildStrokes(maskBitmap, isColorMask, algo, minChunkPixels, scanlineStep).Count;

    private static List<Vector2> SimplifyStroke(List<Vector2> raw, int maxStep = 3)
    {
        if (raw.Count <= 2) return raw;
        var result = new List<Vector2>(raw.Count / 2 + 2) { raw[0] };
        Vector2 lastKept = raw[0];
        Vector2 prevDir = raw[1] - raw[0];
        int runLen = 1;

        for (int i = 1; i < raw.Count - 1; i++)
        {
            Vector2 nextDir = raw[i + 1] - raw[i];
            if (nextDir == prevDir && runLen < maxStep)
            {
                runLen++;
                continue;
            }

            result.Add(raw[i]);
            lastKept = raw[i];
            prevDir = nextDir;
            runLen = 1;
        }

        if (raw[^1] != lastKept)
            result.Add(raw[^1]);

        return result;
    }

    private static List<List<Vector2>> OrderStrokesNearestNeighbor(List<List<Vector2>> strokes)
    {
        if (strokes.Count <= 2) return strokes;

        int firstIdx = 0;
        for (int i = 1; i < strokes.Count; i++)
        {
            if (strokes[i].Count > strokes[firstIdx].Count)
                firstIdx = i;
        }

        var ordered = new List<List<Vector2>>(strokes.Count) { strokes[firstIdx] };
        var used = new bool[strokes.Count];
        used[firstIdx] = true;
        Vector2 curEnd = strokes[firstIdx][^1];

        for (int s = 1; s < strokes.Count; s++)
        {
            int bestIdx = -1;
            bool reverse = false;
            float bestDistSq = float.MaxValue;

            for (int i = 0; i < strokes.Count; i++)
            {
                if (used[i]) continue;
                var candidate = strokes[i];
                float dStart = Vector2.DistanceSquared(curEnd, candidate[0]);
                if (dStart < bestDistSq)
                {
                    bestDistSq = dStart;
                    bestIdx = i;
                    reverse = false;
                }
                float dEnd = Vector2.DistanceSquared(curEnd, candidate[^1]);
                if (dEnd < bestDistSq)
                {
                    bestDistSq = dEnd;
                    bestIdx = i;
                    reverse = true;
                }
            }

            if (bestIdx < 0) break;
            used[bestIdx] = true;
            var chosen = strokes[bestIdx];
            if (reverse) chosen.Reverse();
            ordered.Add(chosen);
            curEnd = chosen[^1];
        }

        return ordered;
    }

    public static async Task<bool> DrawSingleAsync(
        SKBitmap maskBitmap,
        bool isColorMask,
        Vector2 origin,
        DrawSettings settings,
        string? layerHeader = null,
        Action<string>? onStatus = null,
        bool manageHotkeys = true)
    {
        if (manageHotkeys)
        {
            if (IsRunning) return false;
            IsRunning = true;
            IsPaused = false;
            _haltRequested = false;
            NativeInput.KeyReleased += OnGlobalKeyReleased;
        }

        try
        {
            string prefix = string.IsNullOrEmpty(layerHeader) ? "" : $"{layerHeader}\n";

            if (manageHotkeys)
            {
                await NativeInput.WaitMs(160);
            }

            // Ensure target game window is foregrounded right before strokes start
            NativeInput.FocusWindowAt((int)origin.X + maskBitmap.Width / 2, (int)origin.Y + maskBitmap.Height / 2);
            await NativeInput.WaitMs(40);

            onStatus?.Invoke($"{prefix}Planning strokes...");
            int minPx = isColorMask ? settings.MinChunkPixels : Math.Max(1, settings.MinChunkPixels / 2);
            var strokes = BuildStrokes(maskBitmap, isColorMask, settings.Algorithm, minPx, settings.ScanlineStep);

            long stepTicks = Math.Max(1000L, (long)Math.Round(settings.StepDelayMs * TimeSpan.TicksPerMillisecond));

            for (int sIdx = 0; sIdx < strokes.Count; sIdx++)
            {
                if (_haltRequested) break;

                var stroke = strokes[sIdx];
                if (stroke.Count == 0) continue;

                var sw = Stopwatch.StartNew();
                bool isDown = false;

                for (int pIdx = 0; pIdx < stroke.Count; pIdx++)
                {
                    if (_haltRequested) break;

                    int x = (int)(origin.X + stroke[pIdx].X);
                    int y = (int)(origin.Y + stroke[pIdx].Y);

                    if (pIdx == 0 || pIdx == stroke.Count - 1 || pIdx % 25 == 0)
                    {
                        onStatus?.Invoke($"{prefix}Stroke {sIdx + 1}/{strokes.Count}\nPoint {pIdx + 1}/{stroke.Count}");
                    }

                    if (!isDown)
                    {
                        isDown = true;
                        Vector2 curPos = NativeInput.MousePos;
                        Vector2 targetPos = new(x, y);
                        float dist = Vector2.Distance(curPos, targetPos);
                        int lerpSteps = Math.Clamp((int)(dist / 14f), 4, 20);

                        for (int i = 1; i <= lerpSteps; i++)
                        {
                            var pt = Vector2.Lerp(curPos, targetPos, i / (float)lerpSteps);
                            NativeInput.MoveTo((int)pt.X, (int)pt.Y);
                            await NativeInput.WaitTicks(12_000L);
                        }

                        // Short wake nudge so game cursor registers hover cleanly
                        for (int i = 0; i < 2; i++)
                        {
                            NativeInput.MoveTo(Math.Max(0, x - 1), y);
                            await NativeInput.WaitMs(5);
                            NativeInput.MoveTo(x, y);
                            await NativeInput.WaitMs(5);
                        }

                        NativeInput.MouseDown(right: false);
                        await NativeInput.WaitMs(25);
                    }
                    else if (settings.FreeDrawBypass && pIdx % 8000 == 0)
                    {
                        NativeInput.MouseUp(right: false);
                        await NativeInput.WaitMs(15);
                        NativeInput.MouseDown(right: false);
                        await NativeInput.WaitMs(15);
                    }

                    if (IsPaused)
                    {
                        NativeInput.MouseUp(right: false);
                        onStatus?.Invoke($"{prefix}PAUSED (Press \\ to resume)");
                        while (IsPaused && !_haltRequested)
                            await NativeInput.WaitMs(50);
                        if (_haltRequested) break;
                        NativeInput.MoveTo(x, y);
                        await NativeInput.WaitMs(40);
                        NativeInput.MouseDown(right: false);
                        await NativeInput.WaitMs(25);
                    }

                    NativeInput.MoveTo(x, y);
                    await NativeInput.WaitTicks(stepTicks);
                }

                await NativeInput.WaitMs(15);
                NativeInput.MouseUp(right: false);

                if (settings.FreeDrawBypass && !_haltRequested)
                {
                    double minStrokeMs = Math.Clamp(stroke.Count * 1.5, 25.0, 1000.0);
                    double remaining = minStrokeMs - sw.Elapsed.TotalMilliseconds;
                    if (remaining > 0)
                        await NativeInput.WaitMs(remaining);
                }

                if (!_haltRequested && settings.StrokeGapMs > 0)
                    await NativeInput.WaitMs(settings.StrokeGapMs);
            }

            return !_haltRequested;
        }
        finally
        {
            NativeInput.MouseUp(right: false);
            if (manageHotkeys)
            {
                NativeInput.KeyReleased -= OnGlobalKeyReleased;
                IsRunning = false;
                IsPaused = false;
            }
        }
    }

    public static async Task<(bool Completed, int LayersDrawn)> DrawColorLayersAsync(
        List<ColorLayer> layers,
        AutoColorMode mode,
        List<MacroAction> macroActions,
        Vector2 origin,
        DrawSettings settings,
        Action<string>? onStatus = null)
    {
        var activeLayers = layers.Where(l => l.IsEnabled && l.PixelCount > 0).ToList();
        if (activeLayers.Count == 0 || IsRunning) return (false, 0);

        IsRunning = true;
        IsPaused = false;
        _haltRequested = false;
        NativeInput.KeyReleased += OnGlobalKeyReleased;

        int drawnCount = 0;
        try
        {
            await NativeInput.WaitMs(180);

            Vector2 focusPoint = mode == AutoColorMode.PaletteSwatches && activeLayers[0].SwatchPosition.HasValue
                ? activeLayers[0].SwatchPosition!.Value
                : (macroActions.FirstOrDefault(a => a.Position.HasValue)?.Position
                   ?? new Vector2(origin.X + activeLayers[0].MaskBitmap.Width / 2f,
                                  origin.Y + activeLayers[0].MaskBitmap.Height / 2f));
            NativeInput.FocusWindowAt((int)focusPoint.X, (int)focusPoint.Y);
            await NativeInput.WaitMs(80);

            int switchDelay = Math.Max(50, settings.ColorSwitchDelayMs);

            for (int i = 0; i < activeLayers.Count; i++)
            {
                if (_haltRequested) break;

                var layer = activeLayers[i];
                string header = $"Layer {i + 1}/{activeLayers.Count} ({layer.DisplayHex})";
                onStatus?.Invoke($"{header}\nSwitching color...");

                if (mode == AutoColorMode.PaletteSwatches && layer.SwatchPosition.HasValue)
                {
                    var pos = layer.SwatchPosition.Value;
                    await NativeInput.ReliableClickAt((int)pos.X, (int)pos.Y, right: false, holdMs: 45);
                    if (i == 0)
                    {
                        await NativeInput.WaitMs(60);
                        await NativeInput.ReliableClickAt((int)pos.X, (int)pos.Y, right: false, holdMs: 45);
                    }
                    await NativeInput.WaitMs(switchDelay);
                }
                else if (mode == AutoColorMode.QuantizeHex && macroActions.Count > 0)
                {
                    foreach (var step in macroActions.Select(a => a.CloneWithColor(layer.Color)))
                    {
                        if (_haltRequested) break;
                        await step.ExecuteAsync();
                        await NativeInput.WaitMs(Math.Max(15, step.DelayMs));
                    }

                    if (!_haltRequested)
                        await NativeInput.WaitMs(switchDelay);
                }

                if (_haltRequested) break;

                if (settings.PauseBetweenLayers)
                {
                    IsPaused = true;
                    onStatus?.Invoke($"{header}\nPick {layer.DisplayHex}, then press \\ to draw");
                    while (IsPaused && !_haltRequested)
                        await NativeInput.WaitMs(50);
                }

                if (_haltRequested) break;

                await DrawSingleAsync(
                    layer.MaskBitmap,
                    isColorMask: true,
                    origin,
                    settings,
                    layerHeader: header,
                    onStatus: onStatus,
                    manageHotkeys: false);

                if (!_haltRequested)
                    drawnCount++;
            }

            return (!_haltRequested, drawnCount);
        }
        finally
        {
            NativeInput.MouseUp(right: false);
            NativeInput.KeyReleased -= OnGlobalKeyReleased;
            IsRunning = false;
            IsPaused = false;
        }
    }

    private static void OnGlobalKeyReleased(object? sender, KeyboardHookEventArgs e)
    {
        if (e.Data.KeyCode == KeyCode.VcLeftAlt)
        {
            Halt();
        }
        else if (e.Data.KeyCode == KeyCode.VcBackslash)
        {
            IsPaused = !IsPaused;
        }
    }
}
