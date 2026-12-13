using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using AizoAutoDraw.Core.Humanize;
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

public enum DrawMode
{
    Bot = 0,
    Humanize = 1
}

public class DrawSettings
{
    public DrawAlgorithm Algorithm { get; set; } = DrawAlgorithm.DfsConnected;
    public DrawMode Mode { get; set; } = DrawMode.Bot;
    public double HumanizeStrength { get; set; } = 0.5;
    public HumanizeStyle HumanizeStyle { get; set; } = HumanizeStyle.SpeedpaintColor;
    public HumanizeLineExtractor HumanizeLineExtractor { get; set; } = HumanizeLineExtractor.CenterlineSkeleton;
    public HumanizeCanvasType HumanizeCanvasType { get; set; } = HumanizeCanvasType.SingleLayer;
    public bool HumanizeMarkerFill { get; set; } = true;
    public int HumanizeHatchDensity { get; set; } = 3;
    public int HumanizeUndoRealismPct { get; set; } = 0;
    public bool HumanizeGesturePass { get; set; } = false;
    public Vector2? HumanizeStartAnchorNormalized { get; set; }
    public bool BwTwoTonePencil { get; set; } = false;

    // v2.4.0 Auto Brush Thickness (Size) & Auto Transparency (Opacity)
    public bool AutoBrushSizeEnabled { get; set; } = false;
    public bool AutoTransparencyEnabled { get; set; } = false;
    public Vector2? SizeBoxPosition { get; set; }
    public Vector2? TransparencyBoxPosition { get; set; }
    public int BrushSwitchDelayMs { get; set; } = 180;
    public BrushAppPreset BrushPreset { get; set; } = BrushAppPreset.FreeDrawDecimal;
    public double BrushSizeMin { get; set; } = 0.05;
    public double BrushSizeMax { get; set; } = 2.00;
    public int BrushSizeDecimals { get; set; } = 2;
    public OpacityMode OpacityInputMode { get; set; } = OpacityMode.Transparency0To95;
    public int MaxTransparencyPct { get; set; } = 95;
    public bool AppendPercentToTransparency { get; set; } = false;
    public double MarkerFillPixelsPerUnit { get; set; } = 28.0;

    public double TierSizeGesture { get; set; } = 0.15;
    public int TierTranspGesture { get; set; } = 75;
    public double TierSizeMacro { get; set; } = 0.25;
    public int TierTranspMacro { get; set; } = 0;
    public double TierSizeSecondary { get; set; } = 0.20;
    public int TierTranspSecondary { get; set; } = 0;
    public double TierSizeMicro { get; set; } = 0.10;
    public int TierTranspMicro { get; set; } = 0;
    public double TierSizeMarkerFill { get; set; } = 0.50;
    public int TierTranspMarkerFill { get; set; } = 0;
    public double TierSizeCrossHatch { get; set; } = 0.12;
    public int TierTranspCrossHatch { get; set; } = 55;
    public bool HumanizeContourFirst { get; set; } = true;
    public int HumanizeMinContourLength { get; set; } = 4;
    public bool HumanizeCannySketch { get; set; } = false;
    public bool HumanizeOvershoot { get; set; } = true;
    public double HumanizeJitterScale { get; set; } = 1.0;
    public double HumanizeDelayScale { get; set; } = 1.0;
    public long IntervalTicks { get; set; } = 10000;
    public int ClickDelayMs { get; set; } = 600;

    public double StepDelayMs
    {
        get => IntervalTicks / (double)TimeSpan.TicksPerMillisecond;
        set => IntervalTicks = Math.Max(1000L, (long)Math.Round(value * TimeSpan.TicksPerMillisecond));
    }

    public int StrokeGapMs
    {
        get => ClickDelayMs;
        set => ClickDelayMs = Math.Max(0, value);
    }

    public int MinChunkPixels { get; set; } = 1;
    public int ScanlineStep { get; set; } = 2;
    public bool FreeDrawBypass { get; set; } = true;
    public bool SmartStitchStrokes { get; set; } = true;
    public int MaxStitchGapPx { get; set; } = 2;
    public int ColorSwitchDelayMs { get; set; } = 250;
    public bool PauseBetweenLayers { get; set; } = false;
}

public sealed class DrawProgress
{
    public double Percent { get; init; }
    public string Headline { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public string RemainingEta { get; init; } = string.Empty;
}

public static class StrokeEngine
{
    public static volatile bool IsRunning;
    public static volatile bool IsPaused;
    public static volatile bool SkipCurrentLayerRequested;
    private static volatile bool _haltRequested;

    public static KeyCode PauseHotkey { get; set; } = KeyCode.VcBackslash;
    public static KeyCode StopHotkey { get; set; } = KeyCode.VcLeftAlt;
    public static KeyCode SkipLayerHotkey { get; set; } = KeyCode.VcCloseBracket;

    public static void Halt()
    {
        _haltRequested = true;
        IsPaused = false;
        SkipCurrentLayerRequested = false;
    }

    public static void RequestSkipLayer()
    {
        SkipCurrentLayerRequested = true;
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

    public static List<List<Vector2>> GenerateDfsStrokes(
        byte[,] mask,
        int minChunkPixels = 1,
        bool edgeOnly = false,
        bool smartStitch = true,
        int maxStitchGapPx = 2)
    {
        int width = mask.GetLength(0);
        int height = mask.GetLength(1);
        byte[,] workMask = (byte[,])mask.Clone();

        if (edgeOnly)
        {
            byte[,] edges = new byte[width, height];
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                if (workMask[x, y] != 1) continue;
                bool border = x == 0 || y == 0 || x == width - 1 || y == height - 1 ||
                              workMask[x - 1, y] == 0 || workMask[x + 1, y] == 0 ||
                              workMask[x, y - 1] == 0 || workMask[x, y + 1] == 0;
                if (border) edges[x, y] = 1;
            }
            workMask = edges;
        }

        // Orthogonal 4-neighbors first, diagonal 4-neighbors second
        int[] dx = { 1, 0, -1, 0, 1, -1, -1, 1 };
        int[] dy = { 0, 1, 0, -1, 1, 1, -1, -1 };
        int neighborDirs = smartStitch ? 8 : 4;
        int minKeep = Math.Max(1, minChunkPixels);

        // Connected component filter to drop tiny speckles first
        byte[,] visited = new byte[width, height];
        var chunks = new List<List<(int x, int y)>>();
        var queue = new Queue<(int x, int y)>();

        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (workMask[x, y] != 1 || visited[x, y] != 0) continue;
            var comp = new List<(int x, int y)>();
            visited[x, y] = 1;
            queue.Enqueue((x, y));

            while (queue.Count > 0)
            {
                var (cx, cy) = queue.Dequeue();
                comp.Add((cx, cy));
                for (int d = 0; d < neighborDirs; d++)
                {
                    int nx = cx + dx[d], ny = cy + dy[d];
                    if (nx < 0 || nx >= width || ny < 0 || ny >= height) continue;
                    if (workMask[nx, ny] == 1 && visited[nx, ny] == 0)
                    {
                        visited[nx, ny] = 1;
                        queue.Enqueue((nx, ny));
                    }
                }
            }

            if (comp.Count >= minKeep)
            {
                chunks.Add(comp);
            }
            else
            {
                // Clear filtered speckles so lossless retrace never steps onto dropped pixels
                foreach (var (px, py) in comp)
                    workMask[px, py] = 0;
            }
        }

        // Greedy chain traversal within each chunk (+ lossless same-color retrace when smartStitch is enabled)
        var strokes = new List<List<Vector2>>();
        byte[,] drawn = new byte[width, height];

        const int maxRetraceSteps = 36;
        const int maxSmartStrokePts = 240;
        int totalPixels = width * height;
        int[]? bfsStamp = smartStitch ? new int[totalPixels] : null;
        int[]? bfsParent = smartStitch ? new int[totalPixels] : null;
        int[]? bfsDist = smartStitch ? new int[totalPixels] : null;
        var bfsQueue = smartStitch ? new Queue<int>(128) : null;
        var retraceBuf = smartStitch ? new List<int>(maxRetraceSteps + 1) : null;
        int currentStamp = 0;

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
                    for (int d = 0; d < neighborDirs; d++)
                    {
                        int nx = cx + dx[d], ny = cy + dy[d];
                        if (nx < 0 || nx >= width || ny < 0 || ny >= height) continue;
                        if (workMask[nx, ny] == 1 && drawn[nx, ny] == 0)
                        {
                            drawn[nx, ny] = 1;
                            cx = nx;
                            cy = ny;
                            path.Add(new Vector2(cx, cy));
                            moved = true;
                            break;
                        }
                    }

                    if (moved) continue;

                    if (!smartStitch)
                        break;

                    // Lossless same-color retrace bridging: walk ONLY on already-painted workMask == 1 pixels
                    int remainingBudget = maxSmartStrokePts - path.Count;
                    if (remainingBudget < 1)
                        break;

                    int maxDepth = Math.Min(maxRetraceSteps, remainingBudget);
                    currentStamp++;
                    int startIdx = cy * width + cx;
                    bfsStamp![startIdx] = currentStamp;
                    bfsParent![startIdx] = -1;
                    bfsDist![startIdx] = 0;
                    bfsQueue!.Clear();
                    bfsQueue.Enqueue(startIdx);

                    int foundIdx = -1;
                    while (bfsQueue.Count > 0)
                    {
                        int cur = bfsQueue.Dequeue();
                        int dCur = bfsDist[cur];
                        if (dCur >= maxDepth) continue;

                        int ux = cur % width;
                        int uy = cur / width;
                        for (int d = 0; d < 8; d++)
                        {
                            int nx = ux + dx[d], ny = uy + dy[d];
                            if (nx < 0 || nx >= width || ny < 0 || ny >= height) continue;
                            if (workMask[nx, ny] != 1) continue;

                            int nIdx = ny * width + nx;
                            if (bfsStamp[nIdx] == currentStamp) continue;

                            bfsStamp[nIdx] = currentStamp;
                            bfsParent[nIdx] = cur;
                            bfsDist[nIdx] = dCur + 1;

                            if (drawn[nx, ny] == 0)
                            {
                                foundIdx = nIdx;
                                break;
                            }

                            bfsQueue.Enqueue(nIdx);
                        }

                        if (foundIdx >= 0) break;
                    }

                    if (foundIdx < 0)
                        break;

                    retraceBuf!.Clear();
                    int trace = foundIdx;
                    while (trace != startIdx && trace >= 0)
                    {
                        retraceBuf.Add(trace);
                        trace = bfsParent[trace];
                    }

                    for (int r = retraceBuf.Count - 1; r >= 0; r--)
                    {
                        int idx = retraceBuf[r];
                        int rx = idx % width;
                        int ry = idx / width;
                        drawn[rx, ry] = 1;
                        path.Add(new Vector2(rx, ry));
                    }

                    cx = foundIdx % width;
                    cy = foundIdx / width;
                }

                // Classic DFS: preserve every connected 1-px step so Roblox draws crisp continuous lines
                int minPathLen = smartStitch ? 1 : Math.Min(3, minKeep);
                if (path.Count >= minPathLen)
                    strokes.Add(path);
            }
        }

        var ordered = OrderStrokesNearestNeighbor(strokes);

        int clampedGap = smartStitch ? Math.Clamp(maxStitchGapPx, 0, 4) : 0;
        if (smartStitch && clampedGap > 0 && ordered.Count > 1)
        {
            ordered = StitchTinyStrokes(ordered, clampedGap, maxSmartStrokePts);
            ordered = OrderStrokesNearestNeighbor(ordered);
        }

        return ordered;
    }

    private static int CountBresenhamInterior(Vector2 a, Vector2 b)
    {
        int dx = Math.Abs((int)MathF.Round(b.X) - (int)MathF.Round(a.X));
        int dy = Math.Abs((int)MathF.Round(b.Y) - (int)MathF.Round(a.Y));
        return Math.Max(0, Math.Max(dx, dy) - 1);
    }

    private static List<Vector2> BuildBresenhamInterior(Vector2 a, Vector2 b)
    {
        int x0 = (int)MathF.Round(a.X);
        int y0 = (int)MathF.Round(a.Y);
        int x1 = (int)MathF.Round(b.X);
        int y1 = (int)MathF.Round(b.Y);

        var pts = new List<Vector2>();
        int dx = Math.Abs(x1 - x0);
        int dy = Math.Abs(y1 - y0);
        int sx = x0 < x1 ? 1 : -1;
        int sy = y0 < y1 ? 1 : -1;
        int err = dx - dy;

        int cx = x0, cy = y0;
        while (cx != x1 || cy != y1)
        {
            int e2 = 2 * err;
            if (e2 > -dy) { err -= dy; cx += sx; }
            if (e2 < dx) { err += dx; cy += sy; }

            if (cx == x1 && cy == y1) break;
            pts.Add(new Vector2(cx, cy));
        }

        return pts;
    }

    private static List<Vector2> ConcatenateWithBridge(List<Vector2> first, List<Vector2> second)
    {
        Vector2 endA = first[^1];
        Vector2 startB = second[0];
        var bridge = BuildBresenhamInterior(endA, startB);
        bool sameEndpoint = Vector2.DistanceSquared(endA, startB) < 1e-4f;

        var merged = new List<Vector2>(first.Count + bridge.Count + second.Count);
        merged.AddRange(first);
        merged.AddRange(bridge);
        for (int k = sameEndpoint ? 1 : 0; k < second.Count; k++)
            merged.Add(second[k]);

        return merged;
    }

    private static List<List<Vector2>> StitchTinyStrokes(
        List<List<Vector2>> strokes,
        int maxStitchGapPx,
        int maxCombinedPoints = 240)
    {
        if (strokes.Count <= 1 || maxStitchGapPx <= 0)
            return strokes;

        const int shortStrokeLimit = 20;
        float maxDistSq = maxStitchGapPx * (float)maxStitchGapPx + 1e-4f;
        int cellSize = Math.Max(2, maxStitchGapPx + 1);

        var work = new List<List<Vector2>>(strokes.Count);
        foreach (var st in strokes)
        {
            if (st is not null && st.Count > 0)
                work.Add(new List<Vector2>(st));
        }

        int n = work.Count;
        if (n <= 1) return work;

        var removed = new bool[n];
        var grid = new Dictionary<(int gx, int gy), List<int>>(n * 2);

        void AddToCell(Vector2 pt, int idx)
        {
            var key = ((int)MathF.Floor(pt.X / cellSize), (int)MathF.Floor(pt.Y / cellSize));
            if (!grid.TryGetValue(key, out var list))
            {
                list = new List<int>(4);
                grid[key] = list;
            }
            if (!list.Contains(idx))
                list.Add(idx);
        }

        void RegisterEndpoints(int idx)
        {
            var st = work[idx];
            AddToCell(st[0], idx);
            if (st.Count > 1)
                AddToCell(st[^1], idx);
        }

        for (int i = 0; i < n; i++)
            RegisterEndpoints(i);

        var visitedCand = new int[n];
        int candStamp = 0;

        bool mergedAny = true;
        while (mergedAny)
        {
            mergedAny = false;

            for (int i = 0; i < n; i++)
            {
                if (removed[i]) continue;

                while (!removed[i] && work[i].Count < maxCombinedPoints)
                {
                    var sA = work[i];
                    Vector2 aStart = sA[0];
                    Vector2 aEnd = sA[^1];

                    int bestJ = -1;
                    int bestMode = 0;
                    float bestDistSq = float.MaxValue;
                    int bestPartnerLen = int.MaxValue;

                    candStamp++;

                    void ScanAround(Vector2 anchor)
                    {
                        int gx = (int)MathF.Floor(anchor.X / cellSize);
                        int gy = (int)MathF.Floor(anchor.Y / cellSize);

                        for (int oy = -1; oy <= 1; oy++)
                        for (int ox = -1; ox <= 1; ox++)
                        {
                            if (!grid.TryGetValue((gx + ox, gy + oy), out var bucket))
                                continue;

                            for (int b = 0; b < bucket.Count; b++)
                            {
                                int j = bucket[b];
                                if (j == i || removed[j] || visitedCand[j] == candStamp)
                                    continue;
                                visitedCand[j] = candStamp;

                                var sB = work[j];
                                if (sA.Count > shortStrokeLimit && sB.Count > shortStrokeLimit)
                                    continue;
                                if (sA.Count + sB.Count > maxCombinedPoints + 1)
                                    continue;

                                Vector2 bStart = sB[0];
                                Vector2 bEnd = sB[^1];

                                float d0 = Vector2.DistanceSquared(aEnd, bStart);
                                float d1 = Vector2.DistanceSquared(aEnd, bEnd);
                                float d2 = Vector2.DistanceSquared(bEnd, aStart);
                                float d3 = Vector2.DistanceSquared(aStart, bStart);

                                float dMin = d0;
                                int mode = 0;
                                if (d1 < dMin) { dMin = d1; mode = 1; }
                                if (d2 < dMin) { dMin = d2; mode = 2; }
                                if (d3 < dMin) { dMin = d3; mode = 3; }

                                if (dMin > maxDistSq)
                                    continue;

                                var (pFrom, pTo) = mode switch
                                {
                                    0 => (aEnd, bStart),
                                    1 => (aEnd, bEnd),
                                    2 => (bEnd, aStart),
                                    _ => (aStart, bStart)
                                };
                                int bridgeCount = CountBresenhamInterior(pFrom, pTo);
                                int dupAdj = dMin < 1e-4f ? 1 : 0;
                                if (sA.Count + sB.Count + bridgeCount - dupAdj > maxCombinedPoints)
                                    continue;

                                if (dMin < bestDistSq - 1e-4f ||
                                    (MathF.Abs(dMin - bestDistSq) <= 1e-4f &&
                                     (sB.Count < bestPartnerLen || (sB.Count == bestPartnerLen && j < bestJ))))
                                {
                                    bestDistSq = dMin;
                                    bestJ = j;
                                    bestMode = mode;
                                    bestPartnerLen = sB.Count;
                                }
                            }
                        }
                    }

                    ScanAround(aStart);
                    if (sA.Count > 1)
                        ScanAround(aEnd);

                    if (bestJ < 0)
                        break;

                    var sBChosen = work[bestJ];
                    List<Vector2> merged;
                    if (bestMode == 0)
                    {
                        merged = ConcatenateWithBridge(sA, sBChosen);
                    }
                    else if (bestMode == 1)
                    {
                        sBChosen.Reverse();
                        merged = ConcatenateWithBridge(sA, sBChosen);
                    }
                    else if (bestMode == 2)
                    {
                        merged = ConcatenateWithBridge(sBChosen, sA);
                    }
                    else
                    {
                        sA.Reverse();
                        merged = ConcatenateWithBridge(sA, sBChosen);
                    }

                    work[i] = merged;
                    removed[bestJ] = true;
                    RegisterEndpoints(i);
                    mergedAny = true;
                }
            }
        }

        var result = new List<List<Vector2>>(n);
        for (int i = 0; i < n; i++)
        {
            if (!removed[i])
                result.Add(work[i]);
        }

        return result;
    }

    public static unsafe List<List<Vector2>> ExtractAutoCannyContours(
        SKBitmap source,
        double sigma = 0.33,
        int minContourLength = 4)
    {
        if (source is null || source.Width < 3 || source.Height < 3)
            return new List<List<Vector2>>();

        using var working = ColorEngine.EnsureBgra8888(source);
        int width = working.Width;
        int height = working.Height;
        int total = width * height;

        // 1. Grayscale luminance (transparent treated as white paper)
        byte[] gray = new byte[total];
        byte* ptr = (byte*)working.GetPixels().ToPointer();
        for (int i = 0; i < total; i++)
        {
            byte b = ptr[i * 4];
            byte g = ptr[i * 4 + 1];
            byte r = ptr[i * 4 + 2];
            byte a = ptr[i * 4 + 3];
            gray[i] = a < 128 ? (byte)255 : (byte)Math.Clamp((int)Math.Round(0.299 * r + 0.587 * g + 0.114 * b), 0, 255);
        }

        // 2. Separable 5x5 Gaussian blur ({1, 4, 6, 4, 1} / 16) matching AutoDoodle
        float[] tmp = new float[total];
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                int xm2 = Math.Max(0, x - 2);
                int xm1 = Math.Max(0, x - 1);
                int xp1 = Math.Min(width - 1, x + 1);
                int xp2 = Math.Min(width - 1, x + 2);
                tmp[row + x] = (gray[row + xm2] + 4f * gray[row + xm1] + 6f * gray[row + x] + 4f * gray[row + xp1] + gray[row + xp2]) * (1f / 16f);
            }
        }

        byte[] blurred = new byte[total];
        int[] hist = new int[256];
        for (int y = 0; y < height; y++)
        {
            int ym2 = Math.Max(0, y - 2) * width;
            int ym1 = Math.Max(0, y - 1) * width;
            int y0 = y * width;
            int yp1 = Math.Min(height - 1, y + 1) * width;
            int yp2 = Math.Min(height - 1, y + 2) * width;
            for (int x = 0; x < width; x++)
            {
                float val = (tmp[ym2 + x] + 4f * tmp[ym1 + x] + 6f * tmp[y0 + x] + 4f * tmp[yp1 + x] + tmp[yp2 + x]) * (1f / 16f);
                byte bv = (byte)Math.Clamp((int)Math.Round(val), 0, 255);
                blurred[y0 + x] = bv;
                hist[bv]++;
            }
        }

        // 3. Median auto-Canny thresholds (AutoDoodle sigma = 0.33)
        int half = total / 2;
        int acc = 0;
        int median = 128;
        for (int v = 0; v < 256; v++)
        {
            acc += hist[v];
            if (acc >= half)
            {
                median = v;
                break;
            }
        }

        double sig = Math.Clamp(sigma, 0.05, 0.95);
        double lower = Math.Max(0.0, (1.0 - sig) * median);
        double upper = Math.Min(255.0, (1.0 + sig) * median);
        if (upper < 25.0) upper = 30.0;
        if (lower < 10.0) lower = Math.Min(upper * 0.45, 12.0);
        if (upper - lower < 10.0) lower = Math.Max(0.0, upper - 15.0);

        // 4. Sobel gradients + Non-Maximum Suppression + Double-Threshold Hysteresis
        float[] mag = new float[total];
        byte[] dir = new byte[total]; // 0=0deg, 1=45deg, 2=90deg, 3=135deg
        for (int y = 1; y < height - 1; y++)
        {
            int rUp = (y - 1) * width;
            int rMid = y * width;
            int rDn = (y + 1) * width;
            for (int x = 1; x < width - 1; x++)
            {
                float gx = -blurred[rUp + x - 1] + blurred[rUp + x + 1]
                           - 2f * blurred[rMid + x - 1] + 2f * blurred[rMid + x + 1]
                           - blurred[rDn + x - 1] + blurred[rDn + x + 1];
                float gy = -blurred[rUp + x - 1] - 2f * blurred[rUp + x] - blurred[rUp + x + 1]
                           + blurred[rDn + x - 1] + 2f * blurred[rDn + x] + blurred[rDn + x + 1];
                float m = MathF.Sqrt(gx * gx + gy * gy);
                mag[rMid + x] = m;

                if (m > 0f)
                {
                    float angle = MathF.Atan2(gy, gx) * (180f / MathF.PI);
                    if (angle < 0f) angle += 180f;
                    if (angle < 22.5f || angle >= 157.5f) dir[rMid + x] = 0;
                    else if (angle < 67.5f) dir[rMid + x] = 1;
                    else if (angle < 112.5f) dir[rMid + x] = 2;
                    else dir[rMid + x] = 3;
                }
            }
        }

        byte[] edgeState = new byte[total]; // 0=none, 1=weak, 2=strong
        var strongQueue = new Queue<int>();
        for (int y = 1; y < height - 1; y++)
        {
            int row = y * width;
            for (int x = 1; x < width - 1; x++)
            {
                int idx = row + x;
                float m = mag[idx];
                if (m < lower) continue;

                float m1, m2;
                switch (dir[idx])
                {
                    case 0: // horizontal gradient -> compare left/right
                        m1 = mag[idx - 1];
                        m2 = mag[idx + 1];
                        break;
                    case 1: // 45 deg
                        m1 = mag[idx - width - 1];
                        m2 = mag[idx + width + 1];
                        break;
                    case 2: // vertical gradient -> compare up/down
                        m1 = mag[idx - width];
                        m2 = mag[idx + width];
                        break;
                    default: // 135 deg
                        m1 = mag[idx - width + 1];
                        m2 = mag[idx + width - 1];
                        break;
                }

                if (m >= m1 && m >= m2)
                {
                    if (m >= upper)
                    {
                        edgeState[idx] = 2;
                        strongQueue.Enqueue(idx);
                    }
                    else
                    {
                        edgeState[idx] = 1;
                    }
                }
            }
        }

        while (strongQueue.Count > 0)
        {
            int cur = strongQueue.Dequeue();
            int cx = cur % width;
            int cy = cur / width;
            for (int dy = -1; dy <= 1; dy++)
            {
                int ny = cy + dy;
                if (ny <= 0 || ny >= height - 1) continue;
                int nRow = ny * width;
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int nx = cx + dx;
                    if (nx <= 0 || nx >= width - 1) continue;
                    int nIdx = nRow + nx;
                    if (edgeState[nIdx] == 1)
                    {
                        edgeState[nIdx] = 2;
                        strongQueue.Enqueue(nIdx);
                    }
                }
            }
        }

        // 5. Trace smooth continuous 8-neighbor contours (minimum-angle continuation, CHAIN_APPROX_NONE style)
        byte[,] edgeMask = new byte[width, height];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (edgeState[y * width + x] == 2)
                edgeMask[x, y] = 1;
        }

        return TraceContinuousContours(edgeMask, Math.Max(1, minContourLength));
    }

    private static List<List<Vector2>> TraceContinuousContours(byte[,] edgeMask, int minContourLength)
    {
        int width = edgeMask.GetLength(0);
        int height = edgeMask.GetLength(1);
        var visited = new bool[width, height];
        var contours = new List<List<Vector2>>();

        int[] dxs = { 1, 0, -1, 0, 1, -1, -1, 1 };
        int[] dys = { 0, 1, 0, -1, 1, 1, -1, -1 };

        // Start from edge endpoints first (degree 1) so open curves trace end-to-end without splitting in the middle
        for (int pass = 0; pass < 2; pass++)
        {
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                if (edgeMask[x, y] == 0 || visited[x, y]) continue;

                if (pass == 0)
                {
                    int deg = 0;
                    for (int k = 0; k < 8; k++)
                    {
                        int nx = x + dxs[k], ny = y + dys[k];
                        if (nx >= 0 && nx < width && ny >= 0 && ny < height && edgeMask[nx, ny] == 1 && !visited[nx, ny])
                            deg++;
                    }
                    if (deg != 1) continue;
                }

                var stroke = new List<Vector2>();
                int cx = x, cy = y;
                float prevDx = 0f, prevDy = 0f;
                visited[cx, cy] = true;
                stroke.Add(new Vector2(cx, cy));

                while (true)
                {
                    int bestX = -1, bestY = -1;
                    float bestScore = float.NegativeInfinity;

                    for (int k = 0; k < 8; k++)
                    {
                        int nx = cx + dxs[k];
                        int ny = cy + dys[k];
                        if (nx < 0 || nx >= width || ny < 0 || ny >= height) continue;
                        if (edgeMask[nx, ny] == 0 || visited[nx, ny]) continue;

                        bool isOrtho = k < 4;
                        float score = isOrtho ? 0.15f : 0.0f;
                        if (prevDx != 0f || prevDy != 0f)
                        {
                            float len = isOrtho ? 1f : 1.41421356f;
                            float ndx = dxs[k] / len;
                            float ndy = dys[k] / len;
                            score += ndx * prevDx + ndy * prevDy; // prefer straight-ahead continuation
                        }
                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestX = nx;
                            bestY = ny;
                        }
                    }

                    if (bestX < 0) break;

                    float stepDx = bestX - cx;
                    float stepDy = bestY - cy;
                    float stepLen = MathF.Sqrt(stepDx * stepDx + stepDy * stepDy);
                    prevDx = stepDx / stepLen;
                    prevDy = stepDy / stepLen;

                    cx = bestX;
                    cy = bestY;
                    visited[cx, cy] = true;
                    stroke.Add(new Vector2(cx, cy));
                }

                if (stroke.Count >= minContourLength)
                    contours.Add(stroke);
            }
        }

        return contours;
    }

    public static SKBitmap RenderContoursPreview(int width, int height, IReadOnlyList<List<Vector2>> contours)
    {
        var bmp = new SKBitmap(Math.Max(1, width), Math.Max(1, height), SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.White);
        using var paint = new SKPaint
        {
            Color = SKColors.Black,
            StrokeWidth = 1f,
            Style = SKPaintStyle.Stroke,
            IsAntialias = false
        };
        foreach (var contour in contours)
        {
            if (contour.Count == 1)
            {
                canvas.DrawPoint(contour[0].X, contour[0].Y, paint);
            }
            else if (contour.Count > 1)
            {
                using var path = new SKPath();
                path.MoveTo(contour[0].X, contour[0].Y);
                for (int i = 1; i < contour.Count; i++)
                    path.LineTo(contour[i].X, contour[i].Y);
                canvas.DrawPath(path, paint);
            }
        }
        return bmp;
    }

    private static Vector2? ResolveManualStartAnchorPx(DrawSettings? settings, int width, int height)
    {
        if (settings?.HumanizeStartAnchorNormalized is not Vector2 norm || width <= 0 || height <= 0)
            return null;
        return new Vector2(
            Math.Clamp(norm.X, 0f, 1f) * Math.Max(1, width - 1),
            Math.Clamp(norm.Y, 0f, 1f) * Math.Max(1, height - 1));
    }

    public static SKBitmap RenderHumanPlanPreview(
        int width,
        int height,
        IReadOnlyList<HumanStroke> strokes,
        bool paperMode = false,
        SKBitmap? originalGhost = null,
        Vector2? startPinPx = null)
    {
        int w = Math.Max(1, width);
        int h = Math.Max(1, height);
        var bmp = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(paperMode
            ? new SKColor(0xFA, 0xFA, 0xFA, 0xFF)
            : new SKColor(0x0E, 0x0E, 0x12, 0xFF));

        if (originalGhost is not null && originalGhost.Width > 0 && originalGhost.Height > 0)
        {
            using var ghostPaint = new SKPaint
            {
                Color = SKColors.White.WithAlpha(64),
                FilterQuality = SKFilterQuality.Medium,
                IsAntialias = true
            };
            canvas.DrawBitmap(originalGhost, new SKRect(0, 0, w, h), ghostPaint);
        }

        if (strokes is not null && strokes.Count > 0)
        {
            using var paint = new SKPaint
            {
                Style = SKPaintStyle.Stroke,
                IsAntialias = true,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round
            };

            for (int s = 0; s < strokes.Count; s++)
            {
                var hs = strokes[s];
                if (hs?.Points is null || hs.Points.Count == 0) continue;

                if (paperMode)
                {
                    bool isFaint = hs.Tier is StrokeTier.Gesture or StrokeTier.CrossHatch
                                   || (hs.TargetTransparencyPct.HasValue && hs.TargetTransparencyPct.Value >= 40);
                    paint.Color = isFaint
                        ? new SKColor(0x6B, 0x72, 0x80, 0xB8)
                        : new SKColor(0x18, 0x18, 0x1B, 0xFF);
                    paint.StrokeWidth = hs.Tier switch
                    {
                        StrokeTier.Gesture => 1.0f,
                        StrokeTier.MacroStructure => 1.65f,
                        StrokeTier.SecondaryRegion => 1.25f,
                        StrokeTier.MicroDetail => 1.05f,
                        StrokeTier.MarkerFill => 1.55f,
                        StrokeTier.CrossHatch => 1.0f,
                        _ => 1.2f
                    };
                }
                else
                {
                    (paint.Color, paint.StrokeWidth) = hs.Tier switch
                    {
                        StrokeTier.Gesture => (new SKColor(0x64, 0x74, 0x8B, 0x8C), 1.0f),
                        StrokeTier.MacroStructure => (new SKColor(0x22, 0xD3, 0xEE, 0xFF), 1.8f),
                        StrokeTier.SecondaryRegion => (new SKColor(0x60, 0xA5, 0xFA, 0xF0), 1.3f),
                        StrokeTier.MicroDetail => (new SKColor(0xFB, 0xBF, 0x24, 0xF5), 1.1f),
                        StrokeTier.MarkerFill => (new SKColor(0x10, 0xB9, 0x81, 0xB8), 1.6f),
                        StrokeTier.CrossHatch => (new SKColor(0xA8, 0x55, 0xF7, 0xBE), 1.0f),
                        _ => (new SKColor(0xE4, 0xE4, 0xE7, 0xFF), 1.2f)
                    };
                }

                var pts = hs.Points;
                if (pts.Count == 1)
                {
                    canvas.DrawPoint(pts[0].X, pts[0].Y, paint);
                }
                else
                {
                    using var path = new SKPath();
                    path.MoveTo(pts[0].X, pts[0].Y);
                    for (int i = 1; i < pts.Count; i++)
                        path.LineTo(pts[i].X, pts[i].Y);
                    canvas.DrawPath(path, paint);
                }
            }
        }

        if (startPinPx.HasValue)
        {
            DrawStartPinOverlay(canvas, w, h, startPinPx.Value, paperMode);
        }

        return bmp;
    }

    private static void DrawStartPinOverlay(SKCanvas canvas, int width, int height, Vector2 pin, bool paperMode)
    {
        float px = Math.Clamp(pin.X, 4f, Math.Max(4f, width - 5f));
        float py = Math.Clamp(pin.Y, 4f, Math.Max(4f, height - 5f));
        float scale = Math.Clamp(Math.Min(width, height) / 300f, 0.85f, 2.2f);
        float radius = 7.5f * scale;
        float arm = 12f * scale;

        using var haloPaint = new SKPaint
        {
            Color = paperMode ? new SKColor(0xFF, 0xFF, 0xFF, 0xE0) : new SKColor(0x09, 0x09, 0x0B, 0xE0),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 3.6f * scale,
            IsAntialias = true,
            StrokeCap = SKStrokeCap.Round
        };
        using var pinPaint = new SKPaint
        {
            Color = new SKColor(0x3B, 0x82, 0xF6, 0xFF),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2.0f * scale,
            IsAntialias = true,
            StrokeCap = SKStrokeCap.Round
        };
        using var dotPaint = new SKPaint
        {
            Color = new SKColor(0x25, 0x63, 0xEB, 0xFF),
            Style = SKPaintStyle.Fill,
            IsAntialias = true
        };

        // Crosshair halo + cobalt-blue ring & cross
        canvas.DrawCircle(px, py, radius, haloPaint);
        canvas.DrawLine(px - arm, py, px - radius * 0.45f, py, haloPaint);
        canvas.DrawLine(px + radius * 0.45f, py, px + arm, py, haloPaint);
        canvas.DrawLine(px, py - arm, px, py - radius * 0.45f, haloPaint);
        canvas.DrawLine(px, py + radius * 0.45f, px, py + arm, haloPaint);

        canvas.DrawCircle(px, py, radius, pinPaint);
        canvas.DrawLine(px - arm, py, px - radius * 0.45f, py, pinPaint);
        canvas.DrawLine(px + radius * 0.45f, py, px + arm, py, pinPaint);
        canvas.DrawLine(px, py - arm, px, py - radius * 0.45f, pinPaint);
        canvas.DrawLine(px, py + radius * 0.45f, px, py + arm, pinPaint);
        canvas.DrawCircle(px, py, 2.2f * scale, dotPaint);

        // Compact "START" badge pill beside crosshair
        float fontSize = 10.5f * scale;
        using var textPaint = new SKPaint
        {
            Color = SKColors.White,
            TextSize = fontSize,
            IsAntialias = true,
            FakeBoldText = true
        };
        float textW = textPaint.MeasureText("START");
        float padX = 5f * scale;
        float pillW = textW + padX * 2f;
        float pillH = fontSize + 6f * scale;
        float pillX = px + arm + 4f * scale;
        if (pillX + pillW > width - 3f)
            pillX = Math.Max(3f, px - arm - pillW - 4f * scale);
        float pillY = Math.Clamp(py - pillH * 0.5f, 3f, Math.Max(3f, height - pillH - 3f));

        using var pillBg = new SKPaint
        {
            Color = new SKColor(0x1D, 0x4E, 0xD8, 0xEB),
            Style = SKPaintStyle.Fill,
            IsAntialias = true
        };
        using var pillBorder = new SKPaint
        {
            Color = new SKColor(0x93, 0xC5, 0xFD, 0xFF),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.0f * scale,
            IsAntialias = true
        };
        var pillRect = new SKRect(pillX, pillY, pillX + pillW, pillY + pillH);
        canvas.DrawRoundRect(pillRect, 4f * scale, 4f * scale, pillBg);
        canvas.DrawRoundRect(pillRect, 4f * scale, 4f * scale, pillBorder);
        canvas.DrawText("START", pillX + padX, pillY + pillH - 4f * scale, textPaint);
    }

    private static List<List<Vector2>> ExtractHumanizeRawChains(
        SKBitmap sourceBitmap,
        DrawSettings settings,
        int minContourLen)
    {
        List<List<Vector2>> chains = settings.HumanizeLineExtractor switch
        {
            HumanizeLineExtractor.XDoG => LineartExtractor.ExtractXDoGLines(sourceBitmap, minContourLength: minContourLen),
            HumanizeLineExtractor.AutoCanny => ExtractAutoCannyContours(sourceBitmap, sigma: 0.33, minContourLength: minContourLen),
            _ => settings.HumanizeCannySketch
                ? ExtractAutoCannyContours(sourceBitmap, sigma: 0.33, minContourLength: minContourLen)
                : LineartExtractor.ExtractCenterlineSkeleton(sourceBitmap, darknessThreshold: 140, alphaThreshold: 128, minContourLength: minContourLen)
        };

        // Graceful fallback if CenterlineSkeleton found no dark ink on a light/pastel image
        if (chains.Count == 0 && settings.HumanizeLineExtractor == HumanizeLineExtractor.CenterlineSkeleton)
        {
            chains = LineartExtractor.ExtractXDoGLines(sourceBitmap, minContourLength: minContourLen);
            if (chains.Count == 0)
                chains = ExtractAutoCannyContours(sourceBitmap, sigma: 0.33, minContourLength: minContourLen);
        }

        return chains;
    }

    private static int FindDarkestActiveLayerIndex(IReadOnlyList<ColorLayer> layers)
    {
        int bestIdx = -1;
        double bestLum = double.MaxValue;
        int bestPixels = -1;

        for (int i = 0; i < layers.Count; i++)
        {
            var layer = layers[i];
            if (layer is null || !layer.IsEnabled || layer.PixelCount <= 0) continue;
            double lum = 0.299 * layer.Color.Red + 0.587 * layer.Color.Green + 0.114 * layer.Color.Blue;
            if (lum < bestLum - 1e-6 || (Math.Abs(lum - bestLum) <= 1e-6 && layer.PixelCount > bestPixels))
            {
                bestLum = lum;
                bestPixels = layer.PixelCount;
                bestIdx = i;
            }
        }

        return bestIdx;
    }

    private static bool HasAnyActivePixel(byte[,] mask)
    {
        int w = mask.GetLength(0);
        int h = mask.GetLength(1);
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            if (mask[x, y] != 0)
                return true;
        }
        return false;
    }

    private static byte[,] FindUncoveredMaskPixels(
        byte[,] fullMask,
        byte[,] boundaryMask,
        IReadOnlyList<HumanStroke> strokes,
        bool allowAdjacentBoundaryCoverage = true)
    {
        int width = fullMask.GetLength(0);
        int height = fullMask.GetLength(1);
        var covered = new byte[width, height];

        for (int s = 0; s < strokes.Count; s++)
        {
            var pts = strokes[s]?.Points;
            if (pts is null || pts.Count == 0) continue;

            int px = Math.Clamp((int)MathF.Round(pts[0].X), 0, width - 1);
            int py = Math.Clamp((int)MathF.Round(pts[0].Y), 0, height - 1);
            covered[px, py] = 1;

            for (int i = 1; i < pts.Count; i++)
            {
                int nx = Math.Clamp((int)MathF.Round(pts[i].X), 0, width - 1);
                int ny = Math.Clamp((int)MathF.Round(pts[i].Y), 0, height - 1);
                int dx = Math.Abs(nx - px);
                int dy = Math.Abs(ny - py);
                int sx = px < nx ? 1 : -1;
                int sy = py < ny ? 1 : -1;
                int err = dx - dy;

                int cx = px, cy = py;
                while (cx != nx || cy != ny)
                {
                    int e2 = 2 * err;
                    if (e2 > -dy) { err -= dy; cx += sx; }
                    if (e2 < dx) { err += dx; cy += sy; }
                    covered[cx, cy] = 1;
                }

                px = nx;
                py = ny;
            }
        }

        var uncovered = new byte[width, height];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (fullMask[x, y] == 0 || covered[x, y] != 0)
                continue;

            int orthoCovered = 0;
            if (x > 0 && covered[x - 1, y] != 0) orthoCovered++;
            if (x + 1 < width && covered[x + 1, y] != 0) orthoCovered++;
            if (y > 0 && covered[x, y - 1] != 0) orthoCovered++;
            if (y + 1 < height && covered[x, y + 1] != 0) orthoCovered++;

            // Boundary pixels: when allowAdjacentBoundaryCoverage is true (single-pass thin lines),
            // a 2-px brush covers 4-adjacent 1-px neighbors cleanly without spawning 1-px micro-dots;
            // isolated 2-px eye dots and genuinely missed segments have orthoCovered == 0 and are preserved.
            if (boundaryMask[x, y] != 0)
            {
                if (!allowAdjacentBoundaryCoverage || orthoCovered == 0)
                    uncovered[x, y] = 1;
                continue;
            }

            // Interior pixels are covered by a 2-px brush if at least 2 orthogonal neighbors are directly painted;
            // pixels with <= 1 painted orthogonal neighbor indicate a real pinhole or unfilled pocket.
            if (orthoCovered < 2)
                uncovered[x, y] = 1;
        }

        return uncovered;
    }

    private static List<List<Vector2>> ExtractSinglePassThinChains(byte[,] thinMask, DrawSettings settings)
    {
        int width = thinMask.GetLength(0);
        int height = thinMask.GetLength(1);
        int skelMinLen = Math.Clamp(settings.HumanizeMinContourLength, 2, 10);
        var chains = LineartExtractor.ExtractCenterlineSkeleton(thinMask, minContourLength: skelMinLen);

        if (settings.SmartStitchStrokes && chains.Count > 1)
        {
            int gapPx = Math.Clamp(settings.MaxStitchGapPx, 1, 4);
            chains = StitchTinyStrokes(chains, gapPx, maxCombinedPoints: 240);
        }

        // Stamp a realistic circular brush footprint around every skeleton centerline so 1-2 px side-edge
        // crumbs along 3-4 px lines are NOT emitted as separate Pt 1/1 or Pt 2/2 strokes, while preserving
        // genuinely isolated 1-3 px dots (like standalone eye pupils) >= 4 px clear of existing strokes.
        double estLineBrushPx = settings.AutoBrushSizeEnabled
            ? Math.Clamp(settings.TierSizeSecondary, settings.BrushSizeMin, settings.BrushSizeMax) * Math.Clamp(settings.MarkerFillPixelsPerUnit, 0.5, 100.0)
            : 4.0;
        int hitRadius = Math.Clamp((int)Math.Ceiling(estLineBrushPx * 0.5), 2, 5);
        int hitRadiusSq = hitRadius * hitRadius;
        const int isolatedRadius = 4;
        const int isolatedRadiusSq = isolatedRadius * isolatedRadius;

        var hit = new byte[width, height];
        var nearSkeleton = new byte[width, height];
        for (int c = 0; c < chains.Count; c++)
        {
            var pts = chains[c];
            if (pts is null) continue;
            for (int i = 0; i < pts.Count; i++)
            {
                int px = Math.Clamp((int)MathF.Round(pts[i].X), 0, width - 1);
                int py = Math.Clamp((int)MathF.Round(pts[i].Y), 0, height - 1);

                int stampR = Math.Max(hitRadius, isolatedRadius);
                for (int oy = -stampR; oy <= stampR; oy++)
                {
                    int ny = py + oy;
                    if (ny < 0 || ny >= height) continue;
                    int oy2 = oy * oy;
                    for (int ox = -stampR; ox <= stampR; ox++)
                    {
                        int nx = px + ox;
                        if (nx < 0 || nx >= width) continue;
                        int d2 = ox * ox + oy2;
                        if (d2 <= hitRadiusSq)
                            hit[nx, ny] = 1;
                        if (d2 <= isolatedRadiusSq)
                            nearSkeleton[nx, ny] = 1;
                    }
                }
            }
        }

        byte[,] missed = new byte[width, height];
        bool anyMissed = false;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (thinMask[x, y] != 0 && hit[x, y] == 0)
            {
                missed[x, y] = 1;
                anyMissed = true;
            }
        }

        if (anyMissed)
        {
            int minKeepLen = Math.Max(Math.Clamp(settings.HumanizeMinContourLength, 1, 50), 3);
            var missedChains = GenerateDfsStrokes(
                missed,
                minChunkPixels: 1,
                edgeOnly: false,
                smartStitch: true,
                maxStitchGapPx: Math.Max(2, Math.Clamp(settings.MaxStitchGapPx, 0, 4)));

            for (int i = 0; i < missedChains.Count; i++)
            {
                var mc = missedChains[i];
                if (mc is null || mc.Count == 0) continue;

                if (mc.Count >= minKeepLen)
                {
                    chains.Add(mc);
                    continue;
                }

                // Keep tiny < minKeepLen blobs ONLY when genuinely isolated (>= 4 px clear of every skeleton stroke)
                bool isIsolated = true;
                for (int p = 0; p < mc.Count; p++)
                {
                    int mx = Math.Clamp((int)MathF.Round(mc[p].X), 0, width - 1);
                    int my = Math.Clamp((int)MathF.Round(mc[p].Y), 0, height - 1);
                    if (nearSkeleton[mx, my] != 0)
                    {
                        isIsolated = false;
                        break;
                    }
                }

                if (isIsolated)
                    chains.Add(mc);
            }
        }

        return chains;
    }

    private static void CoalesceZoneBrushTargets(IReadOnlyList<HumanStroke> plan, DrawSettings settings)
    {
        if (plan is null || plan.Count <= 1 || settings is null || !settings.AutoBrushSizeEnabled)
            return;

        int CountSwitches()
        {
            int switches = 0;
            string? prev = null;
            for (int i = 0; i < plan.Count; i++)
            {
                var hs = plan[i];
                if (hs?.Points is null || hs.Points.Count == 0) continue;
                var (defSize, _) = BrushToolHelper.ResolveTierBrushTargets(hs.Tier, settings);
                string txt = BrushToolHelper.FormatBrushSize(hs.TargetBrushSize ?? defSize, settings.BrushSizeMin, settings.BrushSizeMax, settings.BrushSizeDecimals);
                if (!string.Equals(prev, txt, StringComparison.Ordinal))
                {
                    switches++;
                    prev = txt;
                }
            }
            return switches;
        }

        if (CountSwitches() <= 8)
            return;

        // Pass 1: unify MacroStructure & SecondaryRegion lineart sizes across connected zones
        for (int i = 0; i < plan.Count; i++)
        {
            var hs = plan[i];
            if (hs is null) continue;
            if (hs.Tier == StrokeTier.MacroStructure || hs.Tier == StrokeTier.SecondaryRegion)
                hs.TargetBrushSize = settings.TierSizeSecondary;
        }

        if (CountSwitches() <= 8)
            return;

        // Pass 2: also unify MicroDetail lineart so multi-zone plans stay <= 8 Size switches while preserving Gesture / MarkerFill / CrossHatch sizes
        for (int i = 0; i < plan.Count; i++)
        {
            var hs = plan[i];
            if (hs is null) continue;
            if (hs.Tier == StrokeTier.MicroDetail)
                hs.TargetBrushSize = settings.TierSizeSecondary;
        }
    }

    private static List<HumanStroke> PruneAndMergeMicroFragments(List<HumanStroke> strokes, int minContourLength)
    {
        if (strokes is null || strokes.Count <= 1)
            return strokes ?? new List<HumanStroke>();

        int minLen = Math.Clamp(minContourLength, 1, 50);
        float minMainArc = MathF.Max(2.5f, minLen - 0.5f);

        var mainStrokes = new List<HumanStroke>(strokes.Count);
        var microStrokes = new List<HumanStroke>();

        for (int i = 0; i < strokes.Count; i++)
        {
            var st = strokes[i];
            if (st?.Points is null || st.Points.Count == 0) continue;
            float arc = st.ArcLength > 0f ? st.ArcLength : HumanStrokeGeometry.ComputeArcLength(st.Points);
            st.ArcLength = arc;

            if (st.Points.Count >= 3 && arc >= minMainArc)
                mainStrokes.Add(st);
            else
                microStrokes.Add(st);
        }

        if (mainStrokes.Count == 0 || microStrokes.Count == 0)
            return strokes;

        const float cellSize = 4f;
        var grid = new Dictionary<long, List<Vector2>>(mainStrokes.Count * 8);
        static long CellKey(int cx, int cy) => ((long)cx << 32) | (uint)cy;

        void AddPointToGrid(Vector2 p)
        {
            int cx = (int)MathF.Floor(p.X / cellSize);
            int cy = (int)MathF.Floor(p.Y / cellSize);
            long key = CellKey(cx, cy);
            if (!grid.TryGetValue(key, out var bucket))
            {
                bucket = new List<Vector2>(8);
                grid[key] = bucket;
            }
            bucket.Add(p);
        }

        for (int i = 0; i < mainStrokes.Count; i++)
        {
            var pts = mainStrokes[i].Points;
            for (int p = 0; p < pts.Count; p++)
                AddPointToGrid(pts[p]);
        }

        float MinDistSqToMain(Vector2 q)
        {
            int cx = (int)MathF.Floor(q.X / cellSize);
            int cy = (int)MathF.Floor(q.Y / cellSize);
            float best = float.MaxValue;
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                if (!grid.TryGetValue(CellKey(cx + dx, cy + dy), out var bucket))
                    continue;
                for (int b = 0; b < bucket.Count; b++)
                {
                    float d2 = Vector2.DistanceSquared(q, bucket[b]);
                    if (d2 < best) best = d2;
                }
            }
            return best;
        }

        const float isolatedClearSq = 3.8f * 3.8f;
        const float mergeEndpointSq = 3.0f * 3.0f;

        var keptIsolated = new List<HumanStroke>();

        for (int i = 0; i < microStrokes.Count; i++)
        {
            var ms = microStrokes[i];
            var mPts = ms.Points;

            bool allClear = true;
            for (int p = 0; p < mPts.Count; p++)
            {
                if (MinDistSqToMain(mPts[p]) < isolatedClearSq)
                {
                    allClear = false;
                    break;
                }
            }

            if (allClear)
            {
                keptIsolated.Add(ms);
                continue;
            }

            if (mPts.Count >= 2 && ms.ArcLength >= 1.2f)
            {
                int bestMainIdx = -1;
                int bestCase = 0;
                float bestD2 = mergeEndpointSq;
                Vector2 mStart = mPts[0];
                Vector2 mEnd = mPts[^1];

                for (int m = 0; m < mainStrokes.Count; m++)
                {
                    var host = mainStrokes[m];
                    if (host.Points.Count >= 220) continue;

                    Vector2 hStart = host.Points[0];
                    Vector2 hEnd = host.Points[^1];

                    float d0 = Vector2.DistanceSquared(hEnd, mStart);
                    if (d0 <= bestD2) { bestD2 = d0; bestMainIdx = m; bestCase = 0; }

                    float d1 = Vector2.DistanceSquared(hEnd, mEnd);
                    if (d1 <= bestD2) { bestD2 = d1; bestMainIdx = m; bestCase = 1; }

                    float d2 = Vector2.DistanceSquared(mEnd, hStart);
                    if (d2 <= bestD2) { bestD2 = d2; bestMainIdx = m; bestCase = 2; }

                    float d3 = Vector2.DistanceSquared(mStart, hStart);
                    if (d3 <= bestD2) { bestD2 = d3; bestMainIdx = m; bestCase = 3; }
                }

                if (bestMainIdx >= 0)
                {
                    var host = mainStrokes[bestMainIdx];
                    var toAdd = new List<Vector2>(mPts);
                    if (bestCase == 0 || bestCase == 1)
                    {
                        if (bestCase == 1) toAdd.Reverse();
                        int skip = Vector2.DistanceSquared(host.Points[^1], toAdd[0]) < 0.25f ? 1 : 0;
                        for (int k = skip; k < toAdd.Count; k++)
                        {
                            host.Points.Add(toAdd[k]);
                            AddPointToGrid(toAdd[k]);
                        }
                    }
                    else
                    {
                        if (bestCase == 3) toAdd.Reverse();
                        int take = Vector2.DistanceSquared(toAdd[^1], host.Points[0]) < 0.25f ? toAdd.Count - 1 : toAdd.Count;
                        if (take > 0)
                        {
                            host.Points.InsertRange(0, toAdd.GetRange(0, take));
                            for (int k = 0; k < take; k++)
                                AddPointToGrid(toAdd[k]);
                        }
                    }
                    host.ArcLength = HumanStrokeGeometry.ComputeArcLength(host.Points);
                    continue;
                }
            }
            // Redundant edge crumb within 3.8 px of a real stroke — dropped
        }

        if (keptIsolated.Count > 0)
            mainStrokes.AddRange(keptIsolated);

        return mainStrokes;
    }

    private static List<HumanStroke> FitBoundaryChainsHighFidelity(
        IReadOnlyList<List<Vector2>> chains,
        byte[,] clampMask,
        double strength,
        double jitterScale,
        Random rng,
        StrokeTier defaultTier,
        int minContourLength = 4)
    {
        var multiPt = new List<List<Vector2>>(chains.Count);
        var singlePt = new List<HumanStroke>();

        for (int i = 0; i < chains.Count; i++)
        {
            var ch = chains[i];
            if (ch is null || ch.Count == 0) continue;
            if (ch.Count == 1)
            {
                singlePt.Add(new HumanStroke
                {
                    Points = new List<Vector2> { ch[0] },
                    Tier = defaultTier,
                    ArcLength = 0f,
                    AllowOvershoot = false,
                    SpeedMultiplier = 0.85
                });
            }
            else
            {
                multiPt.Add(ch);
            }
        }

        var fitted = multiPt.Count > 0
            ? CsiCurveFitter.FitCsiStrokes(
                multiPt,
                humanizeStrength: strength,
                jitterScale: jitterScale,
                maxStrokeLengthPx: 450,
                rng: rng,
                defaultTier: defaultTier,
                highFidelity: true,
                splitAtCorners: false)
            : new List<HumanStroke>();

        for (int i = 0; i < fitted.Count; i++)
        {
            CsiCurveFitter.ClampPointsToMask(fitted[i].Points, clampMask);
            fitted[i].ArcLength = HumanStrokeGeometry.ComputeArcLength(fitted[i].Points);
        }

        if (singlePt.Count > 0)
            fitted.AddRange(singlePt);

        return PruneAndMergeMicroFragments(fitted, minContourLength);
    }

    private static List<HumanStroke> BuildExactFillStrokesForMask(
        byte[,] fullMask,
        byte[,] interiorMask,
        DrawSettings settings,
        double strength,
        double fillBrushDiameterPx,
        Random rand,
        int baseClusterOffset)
    {
        var fills = new List<HumanStroke>();
        int exactStep = Math.Clamp(settings.ScanlineStep, 1, 6);

        if (HasAnyActivePixel(interiorMask))
        {
            // Pass fullMask (not pre-eroded interiorMask) so GenerateMarkerFillStrokes' internal
            // 1-px erosion erodes the mask ONCE to the exact interior instead of double-eroding!
            byte[,] fillSourceMask = fillBrushDiameterPx >= 3.0 ? interiorMask : fullMask;
            var markerFills = ArtisticFillEngine.GenerateMarkerFillStrokes(
                fillSourceMask,
                scanlineStep: exactStep,
                humanizeStrength: strength,
                minStrokePoints: fillBrushDiameterPx >= 3.0 ? 3 : 1,
                rng: rand,
                fillBrushDiameterPx: fillBrushDiameterPx,
                fillBrushSize: settings.TierSizeMarkerFill,
                fallbackBrushSize: settings.TierSizeSecondary,
                fillTransparencyPct: settings.TierTranspMarkerFill);

            for (int i = 0; i < markerFills.Count; i++)
            {
                CsiCurveFitter.ClampPointsToMask(markerFills[i].Points, fullMask);
                markerFills[i].ArcLength = HumanStrokeGeometry.ComputeArcLength(markerFills[i].Points);
                markerFills[i].RegionClusterId += baseClusterOffset;
            }

            fills.AddRange(markerFills);
        }

        return fills;
    }

    private static void AppendUncoveredFallbackStrokes(
        List<HumanStroke> targetList,
        byte[,] fullMask,
        byte[,] boundaryMask,
        IReadOnlyList<HumanStroke> alreadyPlanned,
        DrawSettings settings,
        StrokeTier fallbackTier,
        int clusterId,
        int? targetLayerIndex,
        bool allowAdjacentBoundaryCoverage = true)
    {
        if (settings.AutoBrushSizeEnabled)
            return;

        byte[,] uncovered = FindUncoveredMaskPixels(fullMask, boundaryMask, alreadyPlanned, allowAdjacentBoundaryCoverage);
        if (!HasAnyActivePixel(uncovered))
            return;

        var fbChains = GenerateDfsStrokes(
            uncovered,
            minChunkPixels: Math.Max(1, settings.MinChunkPixels),
            edgeOnly: false,
            smartStitch: true,
            maxStitchGapPx: Math.Max(2, Math.Clamp(settings.MaxStitchGapPx, 0, 4)));

        int minFbKeepLen = Math.Max(3, Math.Clamp(settings.HumanizeMinContourLength, 1, 50));
        Dictionary<long, List<Vector2>>? plannedGrid = null;
        static long FbCellKey(int cx, int cy) => ((long)cx << 32) | (uint)cy;

        bool IsNearPlanned(Vector2 q, float maxDistSq)
        {
            if (plannedGrid is null)
            {
                plannedGrid = new Dictionary<long, List<Vector2>>(alreadyPlanned.Count * 8);
                for (int s = 0; s < alreadyPlanned.Count; s++)
                {
                    var sPts = alreadyPlanned[s]?.Points;
                    if (sPts is null) continue;
                    for (int p = 0; p < sPts.Count; p++)
                    {
                        int gcx = (int)MathF.Floor(sPts[p].X / 4f);
                        int gcy = (int)MathF.Floor(sPts[p].Y / 4f);
                        long key = FbCellKey(gcx, gcy);
                        if (!plannedGrid.TryGetValue(key, out var bkt))
                        {
                            bkt = new List<Vector2>(8);
                            plannedGrid[key] = bkt;
                        }
                        bkt.Add(sPts[p]);
                    }
                }
            }

            int cx = (int)MathF.Floor(q.X / 4f);
            int cy = (int)MathF.Floor(q.Y / 4f);
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                if (!plannedGrid.TryGetValue(FbCellKey(cx + dx, cy + dy), out var bkt))
                    continue;
                for (int b = 0; b < bkt.Count; b++)
                {
                    if (Vector2.DistanceSquared(q, bkt[b]) <= maxDistSq)
                        return true;
                }
            }
            return false;
        }

        const float crumbNearSq = 2.6f * 2.6f;

        for (int i = 0; i < fbChains.Count; i++)
        {
            var pts = fbChains[i];
            if (pts is null || pts.Count == 0) continue;

            if (pts.Count < minFbKeepLen && alreadyPlanned.Count > 0)
            {
                bool touchesExisting = false;
                for (int p = 0; p < pts.Count; p++)
                {
                    if (IsNearPlanned(pts[p], crumbNearSq))
                    {
                        touchesExisting = true;
                        break;
                    }
                }
                if (touchesExisting)
                    continue;
            }

            CsiCurveFitter.ClampPointsToMask(pts, fullMask);
            targetList.Add(new HumanStroke
            {
                Points = pts,
                Tier = fallbackTier,
                RegionClusterId = clusterId,
                ArcLength = HumanStrokeGeometry.ComputeArcLength(pts),
                AllowOvershoot = false,
                SpeedMultiplier = fallbackTier == StrokeTier.MarkerFill ? 1.15 : 0.85,
                TargetLayerIndex = targetLayerIndex
            });
        }
    }

    private static List<HumanStroke> BuildExactMonoMaskPlan(
        byte[,] mask,
        int width,
        int height,
        DrawSettings settings,
        double strength,
        double jitterScale,
        bool includeGesturePass,
        Random rand)
    {
        if (!HasAnyActivePixel(mask))
            return new List<HumanStroke>();

        // v2.7.0 Single-Pass Thin Pencil Lines + Solid Thick Regions:
        // Thin 1-4 px pencil strokes get ONE clean centerline pass; thick >= 5 px solid areas keep exact 1-px perimeter + diagonal marker fill.
        var (thinMask, thickMask) = ArtisticFillEngine.SplitThinAndThickRegions(mask);
        bool hasThin = HasAnyActivePixel(thinMask);
        bool hasThick = HasAnyActivePixel(thickMask);

        int minChunk = Math.Max(1, settings.MinChunkPixels);
        int gapPx = Math.Clamp(settings.MaxStitchGapPx, 0, 4);

        var outlineChains = new List<List<Vector2>>();
        if (hasThin)
            outlineChains.AddRange(ExtractSinglePassThinChains(thinMask, settings));

        byte[,]? thickBoundary = null;
        byte[,]? thickInterior = null;
        if (hasThick)
        {
            var (tBound, thickInt) = ArtisticFillEngine.SplitBoundaryAndInterior(thickMask);
            thickBoundary = tBound;
            thickInterior = thickInt;
            var thickChains = GenerateDfsStrokes(
                thickBoundary,
                minChunkPixels: minChunk,
                edgeOnly: false,
                smartStitch: settings.SmartStitchStrokes,
                maxStitchGapPx: gapPx);
            outlineChains.AddRange(thickChains);
        }

        var fittedOutlines = FitBoundaryChainsHighFidelity(
            outlineChains,
            mask,
            strength,
            jitterScale,
            rand,
            StrokeTier.SecondaryRegion,
            minContourLength: settings.HumanizeMinContourLength);

        var plan = ArtistChoreographer.ChoreographStrokes(
            fittedOutlines,
            width,
            height,
            humanizeStrength: strength,
            includeGesturePass: includeGesturePass,
            rng: rand,
            connectedFormOrder: true,
            manualStartAnchorPx: ResolveManualStartAnchorPx(settings, width, height));

        int maxClusterId = plan.Count > 0 ? plan.Max(s => s.RegionClusterId) : 0;

        if (settings.HumanizeMarkerFill && thickInterior is not null && HasAnyActivePixel(thickInterior))
        {
            double fillDiaPx = settings.AutoBrushSizeEnabled
                ? Math.Clamp(settings.TierSizeMarkerFill, settings.BrushSizeMin, settings.BrushSizeMax) * Math.Clamp(settings.MarkerFillPixelsPerUnit, 0.5, 100.0)
                : 0.0;

            var fills = BuildExactFillStrokesForMask(
                thickMask,
                thickInterior,
                settings,
                strength,
                fillDiaPx,
                rand,
                baseClusterOffset: maxClusterId + 1);

            plan.AddRange(fills);
            if (plan.Count > 0)
                maxClusterId = plan.Max(s => s.RegionClusterId);
        }

        // Guarantee >= 96% pixel recall on solid thick regions without re-tracing single-pass 3-px thin line edges
        if (hasThick && thickBoundary is not null)
        {
            AppendUncoveredFallbackStrokes(
                plan,
                thickMask,
                thickBoundary,
                plan,
                settings,
                fallbackTier: settings.HumanizeMarkerFill && thickInterior is not null && HasAnyActivePixel(thickInterior) ? StrokeTier.MarkerFill : StrokeTier.MicroDetail,
                clusterId: maxClusterId + 1,
                targetLayerIndex: null,
                allowAdjacentBoundaryCoverage: true);
        }

        return plan;
    }

    public static List<HumanStroke> BuildHumanizedMonoPlan(
        SKBitmap maskBitmap,
        DrawSettings settings,
        Random? rng = null,
        SKBitmap? luminanceSource = null)
    {
        if (maskBitmap is null || maskBitmap.Width <= 0 || maskBitmap.Height <= 0)
            return new List<HumanStroke>();

        settings ??= new DrawSettings();
        var rand = rng ?? Random.Shared;
        double strength = Math.Clamp(settings.HumanizeStrength, 0.1, 1.0);
        double jitterScale = Math.Clamp(settings.HumanizeJitterScale, 0.0, 2.0);
        int minContourLen = Math.Clamp(settings.HumanizeMinContourLength, 1, 50);

        List<HumanStroke> plan;

        // v2.6.0 Two-Tone Pencil Depth: faint pencil shading pass first, then crisp bold solid ink on top
        if (settings.BwTwoTonePencil && settings.AutoTransparencyEnabled && luminanceSource is not null)
        {
            var (lightMask, boldMask) = ColorEngine.ComputeTwoTonePencilMasks(luminanceSource, maskBitmap);
            var lightStrokes = BuildExactMonoMaskPlan(
                lightMask,
                maskBitmap.Width,
                maskBitmap.Height,
                settings,
                strength,
                jitterScale,
                includeGesturePass: settings.HumanizeGesturePass,
                rand);

            int lightTransp = Math.Clamp(settings.TierTranspCrossHatch, 50, 70);
            BrushToolHelper.AssignBrushTargets(lightStrokes, settings);
            for (int i = 0; i < lightStrokes.Count; i++)
            {
                lightStrokes[i].TargetTransparencyPct = lightTransp;
                lightStrokes[i].TargetBrushSize = settings.TierSizeMicro;
            }

            int maxLightCluster = lightStrokes.Count > 0 ? lightStrokes.Max(s => s.RegionClusterId) : 0;

            var boldStrokes = BuildExactMonoMaskPlan(
                boldMask,
                maskBitmap.Width,
                maskBitmap.Height,
                settings,
                strength,
                jitterScale,
                includeGesturePass: false,
                rand);

            BrushToolHelper.AssignBrushTargets(boldStrokes, settings);
            CoalesceZoneBrushTargets(boldStrokes, settings);
            for (int i = 0; i < boldStrokes.Count; i++)
            {
                boldStrokes[i].TargetTransparencyPct = 0;
                boldStrokes[i].RegionClusterId += maxLightCluster + 1;
            }

            plan = new List<HumanStroke>(lightStrokes.Count + boldStrokes.Count);
            plan.AddRange(lightStrokes);
            plan.AddRange(boldStrokes);

            if (settings.HumanizeStyle == HumanizeStyle.ShadedSketch)
            {
                int maxCluster = plan.Count > 0 ? plan.Max(s => s.RegionClusterId) : 0;
                var hatches = ArtisticFillEngine.GenerateCrossHatchStrokes(
                    luminanceSource,
                    hatchDensity: Math.Clamp(settings.HumanizeHatchDensity, 1, 5),
                    humanizeStrength: strength,
                    minStrokePoints: Math.Max(3, minContourLen),
                    rng: rand);
                for (int i = 0; i < hatches.Count; i++)
                    hatches[i].RegionClusterId += maxCluster + 1;
                BrushToolHelper.AssignBrushTargets(hatches, settings);
                plan.AddRange(hatches);
            }

            return plan;
        }

        // v2.5.0/v2.6.0 Exact Speedpaint (Bot Quality): exact Bot ScanMask -> crisp perimeter outlines + diagonal marker fills + zero dropped details
        if (settings.HumanizeStyle == HumanizeStyle.SpeedpaintColor)
        {
            byte[,] darkMask = ScanMask(maskBitmap, isColorMask: false);
            plan = BuildExactMonoMaskPlan(
                darkMask,
                maskBitmap.Width,
                maskBitmap.Height,
                settings,
                strength,
                jitterScale,
                includeGesturePass: settings.HumanizeGesturePass,
                rand);

            BrushToolHelper.AssignBrushTargets(plan, settings);
            CoalesceZoneBrushTargets(plan, settings);
            return plan;
        }

        // Stylized modes: ArtistLineart (outlines only) & ShadedSketch (outlines + tonal cross-hatching)
        var rawChains = ExtractHumanizeRawChains(maskBitmap, settings, minContourLen);
        var fitted = CsiCurveFitter.FitCsiStrokes(
            rawChains,
            humanizeStrength: strength,
            jitterScale: jitterScale,
            maxStrokeLengthPx: 450,
            rng: rand,
            highFidelity: true,
            splitAtCorners: false);

        plan = ArtistChoreographer.ChoreographStrokes(
            fitted,
            maskBitmap.Width,
            maskBitmap.Height,
            humanizeStrength: strength,
            includeGesturePass: settings.HumanizeGesturePass,
            rng: rand,
            connectedFormOrder: true,
            manualStartAnchorPx: ResolveManualStartAnchorPx(settings, maskBitmap.Width, maskBitmap.Height));

        int maxStylizedCluster = plan.Count > 0 ? plan.Max(s => s.RegionClusterId) : 0;

        if (settings.HumanizeStyle == HumanizeStyle.ShadedSketch)
        {
            var hatches = ArtisticFillEngine.GenerateCrossHatchStrokes(
                luminanceSource ?? maskBitmap,
                hatchDensity: Math.Clamp(settings.HumanizeHatchDensity, 1, 5),
                humanizeStrength: strength,
                minStrokePoints: Math.Max(3, minContourLen),
                rng: rand);

            for (int i = 0; i < hatches.Count; i++)
                hatches[i].RegionClusterId += maxStylizedCluster + 1;

            plan.AddRange(hatches);
        }

        // Fallback safety: if bitmap had ink too small for minContourLen, preserve basic DFS strokes
        if (plan.Count == 0)
        {
            byte[,] mask = ScanMask(maskBitmap, isColorMask: false);
            var fallback = GenerateDfsStrokes(mask, minChunkPixels: 1, edgeOnly: false, smartStitch: settings.SmartStitchStrokes, maxStitchGapPx: Math.Clamp(settings.MaxStitchGapPx, 0, 4));
            var fbFitted = FitBoundaryChainsHighFidelity(fallback, mask, strength, jitterScale, rand, StrokeTier.SecondaryRegion, minContourLength: 1);
            plan = ArtistChoreographer.ChoreographStrokes(
                fbFitted,
                maskBitmap.Width,
                maskBitmap.Height,
                strength,
                includeGesturePass: false,
                rng: rand,
                connectedFormOrder: true,
                manualStartAnchorPx: ResolveManualStartAnchorPx(settings, maskBitmap.Width, maskBitmap.Height));
        }

        BrushToolHelper.AssignBrushTargets(plan, settings);
        CoalesceZoneBrushTargets(plan, settings);
        return plan;
    }

    public static (List<HumanStroke> Lineart, Dictionary<int, List<HumanStroke>> LayerFills) BuildHumanizedColorSpeedpaintPlan(
        SKBitmap sourceBitmap,
        IReadOnlyList<ColorLayer> layers,
        DrawSettings settings,
        Random? rng = null)
    {
        var emptyLineart = new List<HumanStroke>();
        var layerFills = new Dictionary<int, List<HumanStroke>>();
        if (layers is null || layers.Count == 0)
            return (emptyLineart, layerFills);

        settings ??= new DrawSettings();
        var rand = rng ?? Random.Shared;
        double strength = Math.Clamp(settings.HumanizeStrength, 0.1, 1.0);
        double jitterScale = Math.Clamp(settings.HumanizeJitterScale, 0.0, 2.0);
        int minContourLen = Math.Clamp(settings.HumanizeMinContourLength, 1, 50);

        int firstValidIdx = -1;
        for (int i = 0; i < layers.Count; i++)
        {
            if (layers[i]?.MaskBitmap is not null && layers[i].IsEnabled && layers[i].PixelCount > 0)
            {
                firstValidIdx = i;
                break;
            }
        }

        if (firstValidIdx < 0)
            return (emptyLineart, layerFills);

        int canvasW = sourceBitmap?.Width ?? layers[firstValidIdx].MaskBitmap.Width;
        int canvasH = sourceBitmap?.Height ?? layers[firstValidIdx].MaskBitmap.Height;
        int inkLayerIdx = FindDarkestActiveLayerIndex(layers);

        int minChunk = Math.Max(1, settings.MinChunkPixels);
        int gapPx = Math.Clamp(settings.MaxStitchGapPx, 0, 4);
        double fillBrushDiameterPx = settings.AutoBrushSizeEnabled
            ? Math.Clamp(settings.TierSizeMarkerFill, settings.BrushSizeMin, settings.BrushSizeMax) * Math.Clamp(settings.MarkerFillPixelsPerUnit, 0.5, 100.0)
            : 0.0;

        // 1. Build darkest / ink layer directly from its exact ColorLayer.MaskBitmap (Bot-quality fidelity + v2.7.0 thin/thick split)
        List<HumanStroke> lineart;
        if (inkLayerIdx >= 0 && layers[inkLayerIdx].MaskBitmap is not null)
        {
            byte[,] inkMask = ScanMask(layers[inkLayerIdx].MaskBitmap, isColorMask: true);
            var (inkThin, inkThick) = ArtisticFillEngine.SplitThinAndThickRegions(inkMask);
            bool hasInkThin = HasAnyActivePixel(inkThin);
            bool hasInkThick = HasAnyActivePixel(inkThick);

            var inkOutlineChains = new List<List<Vector2>>();
            if (hasInkThin)
                inkOutlineChains.AddRange(ExtractSinglePassThinChains(inkThin, settings));

            byte[,]? inkThickInterior = null;
            if (hasInkThick)
            {
                var (inkThickBoundary, inkThickInt) = ArtisticFillEngine.SplitBoundaryAndInterior(inkThick);
                inkThickInterior = inkThickInt;
                inkOutlineChains.AddRange(GenerateDfsStrokes(
                    inkThickBoundary,
                    minChunkPixels: minChunk,
                    edgeOnly: false,
                    smartStitch: settings.SmartStitchStrokes,
                    maxStitchGapPx: gapPx));
            }

            var fittedInk = FitBoundaryChainsHighFidelity(
                inkOutlineChains,
                inkMask,
                strength,
                jitterScale,
                rand,
                StrokeTier.SecondaryRegion,
                minContourLength: settings.HumanizeMinContourLength);

            lineart = ArtistChoreographer.ChoreographStrokes(
                fittedInk,
                canvasW,
                canvasH,
                humanizeStrength: strength,
                includeGesturePass: settings.HumanizeGesturePass,
                rng: rand,
                connectedFormOrder: true,
                manualStartAnchorPx: ResolveManualStartAnchorPx(settings, canvasW, canvasH));

            for (int i = 0; i < lineart.Count; i++)
                lineart[i].TargetLayerIndex = inkLayerIdx;

            // If darkest layer also contains thick interior regions (dark hair/clothes/solid blocks),
            // generate tight diagonal marker fills for its interior so nothing looks hollow!
            var inkFills = new List<HumanStroke>();
            if (settings.HumanizeMarkerFill && inkThickInterior is not null && HasAnyActivePixel(inkThickInterior))
            {
                inkFills.AddRange(BuildExactFillStrokesForMask(
                    inkThick,
                    inkThickInterior,
                    settings,
                    strength,
                    fillBrushDiameterPx,
                    rand,
                    baseClusterOffset: 1));
            }
            else if (!settings.HumanizeMarkerFill && inkThickInterior is not null && HasAnyActivePixel(inkThickInterior))
            {
                var intChains = GenerateDfsStrokes(inkThickInterior, minChunkPixels: minChunk, edgeOnly: false, smartStitch: settings.SmartStitchStrokes, maxStitchGapPx: gapPx);
                var intCsi = FitBoundaryChainsHighFidelity(intChains, inkMask, strength, jitterScale, rand, StrokeTier.MarkerFill);
                int nextCid = 1;
                inkFills.AddRange(ArtistChoreographer.ClusterStrokesSpatially(intCsi, canvasW, canvasH, strength, ref nextCid, rand));
            }

            // Ensure >= 96% recall on color-layer ink borders (e.g., 2-px cel-shaded borders)
            var (inkFullBoundary, _) = ArtisticFillEngine.SplitBoundaryAndInterior(inkMask);
            var combinedInkCheck = new List<HumanStroke>(lineart.Count + inkFills.Count);
            combinedInkCheck.AddRange(lineart);
            combinedInkCheck.AddRange(inkFills);
            if (inkFills.Count > 0)
            {
                int nextInkCid = inkFills.Max(s => s.RegionClusterId) + 1;
                AppendUncoveredFallbackStrokes(inkFills, inkMask, inkFullBoundary, combinedInkCheck, settings, StrokeTier.MarkerFill, nextInkCid, inkLayerIdx, allowAdjacentBoundaryCoverage: false);
            }
            else
            {
                int nextLineCid = lineart.Count > 0 ? lineart.Max(s => s.RegionClusterId) + 1 : 1;
                AppendUncoveredFallbackStrokes(lineart, inkMask, inkFullBoundary, combinedInkCheck, settings, StrokeTier.MicroDetail, nextLineCid, inkLayerIdx, allowAdjacentBoundaryCoverage: false);
            }

            for (int f = 0; f < inkFills.Count; f++)
                inkFills[f].TargetLayerIndex = inkLayerIdx;

            if (inkFills.Count > 0)
            {
                BrushToolHelper.AssignBrushTargets(inkFills, settings);
                layerFills[inkLayerIdx] = inkFills;
            }
        }
        else
        {
            var rawLineChains = sourceBitmap is not null
                ? ExtractHumanizeRawChains(sourceBitmap, settings, minContourLen)
                : new List<List<Vector2>>();
            var fittedLineart = CsiCurveFitter.FitCsiStrokes(rawLineChains, strength, jitterScale, maxStrokeLengthPx: 450, rng: rand, highFidelity: true, splitAtCorners: false);
            lineart = ArtistChoreographer.ChoreographStrokes(
                fittedLineart,
                canvasW,
                canvasH,
                strength,
                includeGesturePass: settings.HumanizeGesturePass,
                rng: rand,
                connectedFormOrder: true,
                manualStartAnchorPx: ResolveManualStartAnchorPx(settings, canvasW, canvasH));
        }

        BrushToolHelper.AssignBrushTargets(lineart, settings);
        CoalesceZoneBrushTargets(lineart, settings);

        // 2. Build EVERY non-ink active color layer directly from its exact ColorLayer.MaskBitmap:
        //    exact perimeter contours first (zero white seams/halos) + tight diagonal marker fill + zero dropped micro-details
        for (int idx = 0; idx < layers.Count; idx++)
        {
            if (idx == inkLayerIdx)
                continue;

            var layer = layers[idx];
            if (layer is null || !layer.IsEnabled || layer.PixelCount <= 0 || layer.MaskBitmap is null)
                continue;

            byte[,] mask = ScanMask(layer.MaskBitmap, isColorMask: true);
            if (!HasAnyActivePixel(mask))
                continue;

            var (boundaryMask, interiorMask) = ArtisticFillEngine.SplitBoundaryAndInterior(mask);
            var layerStrokes = new List<HumanStroke>();
            int nextClusterId = 1;

            // 2a. Exact perimeter contours (clamped strictly inside mask -> zero white seams along touching boundaries)
            var boundaryChains = GenerateDfsStrokes(
                boundaryMask,
                minChunkPixels: minChunk,
                edgeOnly: false,
                smartStitch: settings.SmartStitchStrokes,
                maxStitchGapPx: gapPx);

            if (boundaryChains.Count > 0)
            {
                var perimeterStrokes = FitBoundaryChainsHighFidelity(
                    boundaryChains,
                    mask,
                    strength,
                    jitterScale,
                    rand,
                    StrokeTier.MarkerFill);

                var clusteredPerim = ArtistChoreographer.ClusterStrokesSpatially(
                    perimeterStrokes,
                    canvasW,
                    canvasH,
                    strength,
                    ref nextClusterId,
                    rand);

                if (settings.AutoBrushSizeEnabled)
                {
                    for (int p = 0; p < clusteredPerim.Count; p++)
                    {
                        clusteredPerim[p].TargetBrushSize = settings.TierSizeSecondary;
                        clusteredPerim[p].TargetTransparencyPct = settings.TierTranspMarkerFill;
                    }
                }

                layerStrokes.AddRange(clusteredPerim);
            }

            // 2b. Interior diagonal marker fills using EXACT settings.ScanlineStep (preserving v2.4 brush-aware erosion)
            if (settings.HumanizeMarkerFill && HasAnyActivePixel(interiorMask))
            {
                var interiorFills = BuildExactFillStrokesForMask(
                    mask,
                    interiorMask,
                    settings,
                    strength,
                    fillBrushDiameterPx,
                    rand,
                    baseClusterOffset: nextClusterId);

                layerStrokes.AddRange(interiorFills);
                if (layerStrokes.Count > 0)
                    nextClusterId = layerStrokes.Max(s => s.RegionClusterId) + 1;
            }
            else if (!settings.HumanizeMarkerFill && HasAnyActivePixel(interiorMask))
            {
                var intChains = GenerateDfsStrokes(
                    interiorMask,
                    minChunkPixels: minChunk,
                    edgeOnly: false,
                    smartStitch: settings.SmartStitchStrokes,
                    maxStitchGapPx: gapPx);
                var intCsi = FitBoundaryChainsHighFidelity(intChains, mask, strength, jitterScale, rand, StrokeTier.MarkerFill);
                var clusteredInt = ArtistChoreographer.ClusterStrokesSpatially(intCsi, canvasW, canvasH, strength, ref nextClusterId, rand);
                layerStrokes.AddRange(clusteredInt);
            }

            // 2c. Guarantee >= 96% recall & 0% dropped micro-dots/pinholes on every color layer
            AppendUncoveredFallbackStrokes(layerStrokes, mask, boundaryMask, layerStrokes, settings, StrokeTier.MarkerFill, nextClusterId, idx);

            for (int f = 0; f < layerStrokes.Count; f++)
                layerStrokes[f].TargetLayerIndex = idx;

            BrushToolHelper.AssignBrushTargets(layerStrokes, settings);

            if (layerStrokes.Count > 0)
                layerFills[idx] = layerStrokes;
        }

        return (lineart, layerFills);
    }

    public static List<HumanStroke> OrderSpeedpaintPlanStrokes(
        IReadOnlyList<HumanStroke> lineart,
        IReadOnlyDictionary<int, List<HumanStroke>> layerFills,
        IReadOnlyList<ColorLayer> layers,
        HumanizeCanvasType canvasType)
    {
        var ordered = new List<HumanStroke>();
        var orderedLayerIndices = layerFills.Keys
            .Where(idx => idx >= 0 && idx < layers.Count && layers[idx].IsEnabled && layers[idx].PixelCount > 0)
            .OrderByDescending(idx =>
            {
                var c = layers[idx].Color;
                return 0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue;
            })
            .ThenByDescending(idx => layers[idx].PixelCount)
            .ToList();

        if (canvasType == HumanizeCanvasType.MultiLayer)
        {
            if (lineart is not null && lineart.Count > 0)
                ordered.AddRange(lineart);

            foreach (int idx in orderedLayerIndices)
                ordered.AddRange(layerFills[idx]);
        }
        else
        {
            foreach (int idx in orderedLayerIndices)
                ordered.AddRange(layerFills[idx]);

            if (lineart is not null && lineart.Count > 0)
                ordered.AddRange(lineart);
        }

        return ordered;
    }

    public static List<HumanStroke> EnforceFreeDrawMaxHumanStrokeLength(
        IReadOnlyList<HumanStroke> strokes,
        int maxPointsPerStroke = 250)
    {
        if (strokes is null || strokes.Count == 0)
            return new List<HumanStroke>();

        int maxPts = Math.Max(2, maxPointsPerStroke);
        int minTail = Math.Min(30, maxPts / 3);
        var result = new List<HumanStroke>(strokes.Count);

        for (int s = 0; s < strokes.Count; s++)
        {
            var hs = strokes[s];
            if (hs?.Points is null || hs.Points.Count == 0) continue;

            var pts = hs.Points;
            if (pts.Count <= maxPts)
            {
                result.Add(new HumanStroke
                {
                    Points = new List<Vector2>(pts),
                    Tier = hs.Tier,
                    RegionClusterId = hs.RegionClusterId,
                    ArcLength = hs.ArcLength > 0f ? hs.ArcLength : HumanStrokeGeometry.ComputeArcLength(pts),
                    ImportanceScore = hs.ImportanceScore,
                    AllowOvershoot = hs.AllowOvershoot,
                    SpeedMultiplier = hs.SpeedMultiplier,
                    TargetLayerIndex = hs.TargetLayerIndex,
                    TargetBrushSize = hs.TargetBrushSize,
                    TargetTransparencyPct = hs.TargetTransparencyPct,
                    FillBrushRadiusPx = hs.FillBrushRadiusPx
                });
                continue;
            }

            int start = 0;
            while (start < pts.Count)
            {
                int remaining = pts.Count - start;
                if (remaining <= maxPts)
                {
                    var tail = pts.GetRange(start, remaining);
                    result.Add(new HumanStroke
                    {
                        Points = tail,
                        Tier = hs.Tier,
                        RegionClusterId = hs.RegionClusterId,
                        ArcLength = HumanStrokeGeometry.ComputeArcLength(tail),
                        ImportanceScore = hs.ImportanceScore,
                        AllowOvershoot = hs.AllowOvershoot,
                        SpeedMultiplier = hs.SpeedMultiplier,
                        TargetLayerIndex = hs.TargetLayerIndex,
                        TargetBrushSize = hs.TargetBrushSize,
                        TargetTransparencyPct = hs.TargetTransparencyPct,
                        FillBrushRadiusPx = hs.FillBrushRadiusPx
                    });
                    break;
                }

                int take = maxPts;
                if (remaining <= (2 * maxPts - 1) && (remaining - (maxPts - 1)) < minTail)
                    take = (remaining + 1) / 2;

                var seg = pts.GetRange(start, take);
                result.Add(new HumanStroke
                {
                    Points = seg,
                    Tier = hs.Tier,
                    RegionClusterId = hs.RegionClusterId,
                    ArcLength = HumanStrokeGeometry.ComputeArcLength(seg),
                    ImportanceScore = hs.ImportanceScore,
                    AllowOvershoot = hs.AllowOvershoot,
                    SpeedMultiplier = hs.SpeedMultiplier,
                    TargetLayerIndex = hs.TargetLayerIndex,
                    TargetBrushSize = hs.TargetBrushSize,
                    TargetTransparencyPct = hs.TargetTransparencyPct,
                    FillBrushRadiusPx = hs.FillBrushRadiusPx
                });
                start += take - 1; // 1-point overlap preserves seamless continuity
            }
        }

        return result;
    }

    public static List<List<Vector2>> BuildContourFirstHumanizeStrokes(
        byte[,] mask,
        DrawAlgorithm algo,
        int minChunkPixels,
        int scanlineStep,
        double strength,
        int minContourLength = 4,
        bool smartStitch = true,
        int maxStitchGapPx = 2,
        Random? rng = null)
    {
        int width = mask.GetLength(0);
        int height = mask.GetLength(1);
        int minLen = Math.Clamp(minContourLength, 1, 50);

        byte[,] edgeMask = new byte[width, height];
        byte[,] interiorMask = new byte[width, height];
        int edgePixels = 0;
        int interiorPixels = 0;

        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (mask[x, y] == 0) continue;
            bool isBoundary = x == 0 || y == 0 || x == width - 1 || y == height - 1
                              || mask[x - 1, y] == 0 || mask[x + 1, y] == 0
                              || mask[x, y - 1] == 0 || mask[x, y + 1] == 0;
            if (isBoundary)
            {
                edgeMask[x, y] = 1;
                edgePixels++;
            }
            else
            {
                interiorMask[x, y] = 1;
                interiorPixels++;
            }
        }

        if (edgePixels == 0 && interiorPixels == 0)
            return new List<List<Vector2>>();

        var combined = new List<List<Vector2>>();

        // 1. Trace outer structural contours FIRST (AutoDoodle artist-sketch feel, filtering < minLen dust)
        if (edgePixels > 0)
        {
            var rawOutlines = GenerateDfsStrokes(
                edgeMask,
                minChunkPixels: Math.Max(minChunkPixels, minLen),
                edgeOnly: false,
                smartStitch: smartStitch,
                maxStitchGapPx: maxStitchGapPx);
            var filteredOutlines = rawOutlines.Where(s => s.Count >= minLen).ToList();
            if (filteredOutlines.Count > 0)
                combined.AddRange(HumanizeStrokeOrderAndSegmentation(filteredOutlines, strength, rng));
        }

        // 2. Then trace interior fills (unless EdgeOutline was requested)
        if (algo != DrawAlgorithm.EdgeOutline && interiorPixels > 0)
        {
            var rawInterior = algo == DrawAlgorithm.FastFillZigZag
                ? GenerateScanlineStrokes(interiorMask, scanlineStep, Math.Max(minChunkPixels, minLen))
                : GenerateDfsStrokes(interiorMask, Math.Max(minChunkPixels, minLen), edgeOnly: false, smartStitch: smartStitch, maxStitchGapPx: maxStitchGapPx);

            var filteredInterior = rawInterior.Where(s => s.Count >= minLen).ToList();
            if (filteredInterior.Count > 0)
                combined.AddRange(HumanizeStrokeOrderAndSegmentation(filteredInterior, strength, rng));
        }

        // Fallback safety: if mask only had tiny fragments smaller than minLen, preserve the largest stroke
        if (combined.Count == 0)
        {
            var fallback = GenerateDfsStrokes(mask, minChunkPixels: 1, edgeOnly: false, smartStitch: smartStitch, maxStitchGapPx: maxStitchGapPx);
            if (fallback.Count > 0)
            {
                var largest = fallback.OrderByDescending(s => s.Count).First();
                combined.Add(largest);
            }
        }

        return combined;
    }

    public static List<List<Vector2>> BuildStrokes(
        SKBitmap maskBitmap,
        bool isColorMask,
        DrawAlgorithm algo,
        int minChunkPixels,
        int scanlineStep,
        DrawMode mode = DrawMode.Bot,
        double humanizeStrength = 0.5,
        Random? rng = null,
        bool smartStitch = true,
        int maxStitchGapPx = 2,
        bool contourFirst = false,
        int minContourLength = 1)
    {
        byte[,] mask = ScanMask(maskBitmap, isColorMask);

        if (mode == DrawMode.Humanize && contourFirst)
        {
            return BuildContourFirstHumanizeStrokes(
                mask,
                algo,
                minChunkPixels,
                scanlineStep,
                humanizeStrength,
                Math.Max(1, minContourLength),
                smartStitch,
                maxStitchGapPx,
                rng);
        }

        var strokes = algo switch
        {
            DrawAlgorithm.FastFillZigZag => GenerateScanlineStrokes(mask, scanlineStep, minChunkPixels),
            DrawAlgorithm.EdgeOutline => GenerateDfsStrokes(mask, minChunkPixels, edgeOnly: true, smartStitch: smartStitch, maxStitchGapPx: maxStitchGapPx),
            _ => GenerateDfsStrokes(mask, minChunkPixels, edgeOnly: false, smartStitch: smartStitch, maxStitchGapPx: maxStitchGapPx)
        };

        if (mode == DrawMode.Humanize)
        {
            if (minContourLength > 1)
            {
                var filtered = strokes.Where(s => s.Count >= minContourLength).ToList();
                if (filtered.Count > 0) strokes = filtered;
            }
            return HumanizeStrokeOrderAndSegmentation(strokes, humanizeStrength, rng);
        }

        return strokes;
    }

    public static int EstimateStrokeCount(
        SKBitmap maskBitmap,
        bool isColorMask,
        DrawAlgorithm algo,
        int minChunkPixels,
        int scanlineStep,
        DrawMode mode = DrawMode.Bot,
        double humanizeStrength = 0.5,
        bool smartStitch = true,
        int maxStitchGapPx = 2,
        bool contourFirst = false,
        int minContourLength = 1) =>
        BuildStrokes(
            maskBitmap,
            isColorMask,
            algo,
            minChunkPixels,
            scanlineStep,
            mode,
            humanizeStrength,
            mode == DrawMode.Humanize ? new Random(42) : null,
            smartStitch,
            maxStitchGapPx,
            contourFirst,
            minContourLength).Count;

    public static TimeSpan EstimateDrawDuration(
        IEnumerable<int> strokePointCounts,
        DrawSettings settings,
        int layerCount = 1)
    {
        if (strokePointCounts is null)
            return TimeSpan.Zero;

        settings ??= new DrawSettings();
        bool isHumanize = settings.Mode == DrawMode.Humanize;
        double strength = Math.Clamp(settings.HumanizeStrength, 0.1, 1.0);
        double baseStepMs = Math.Max(1000L, settings.IntervalTicks) / (double)TimeSpan.TicksPerMillisecond;
        double avgStepMs = isHumanize ? baseStepMs * (1.18 + 0.22 * strength) : baseStepMs;

        // Expand strokes > 250 pts when FreeDrawBypass is active to mirror EnforceFreeDrawMaxStrokeLength
        var effectiveCounts = new List<int>();
        foreach (int rawPts in strokePointCounts)
        {
            if (rawPts <= 0) continue;
            if (settings.FreeDrawBypass && rawPts > 250)
            {
                int rem = rawPts;
                while (rem > 250)
                {
                    int take = (rem <= 499 && (rem - 249) < 30) ? (rem + 1) / 2 : 250;
                    effectiveCounts.Add(take);
                    rem -= (take - 1);
                }
                if (rem > 0)
                    effectiveCounts.Add(rem);
            }
            else
            {
                effectiveCounts.Add(rawPts);
            }
        }

        int totalStrokes = effectiveCounts.Count;
        if (totalStrokes == 0)
            return TimeSpan.Zero;

        // Typical adaptive lerp (~40 ms) + mouse-down/wake/mouse-up settle (~77 ms)
        double fixedPerStrokeMs = isHumanize ? 125.0 : 117.0;
        double avgHumanCooldownJitterMs = isHumanize ? 0.5 * (45.0 + 75.0 * strength) : 0.0;
        double amortizedMicroPauseMs = isHumanize ? (90.0 / 16.0) : 0.0;

        double totalMs = 240.0; // Initial startup + focus window settle
        int layers = Math.Max(1, layerCount);
        if (layers > 1)
        {
            double perLayerSwitchMs = Math.Max(50, settings.ColorSwitchDelayMs) + 360.0;
            totalMs += layers * perLayerSwitchMs;
        }

        for (int i = 0; i < totalStrokes; i++)
        {
            int pts = effectiveCounts[i];
            double strokeElapsedMs = fixedPerStrokeMs + pts * avgStepMs;
            totalMs += strokeElapsedMs;

            if (i + 1 < totalStrokes)
            {
                if (settings.FreeDrawBypass)
                {
                    int targetPeriodMs = Math.Max(Math.Max(0, settings.ClickDelayMs), 1000);
                    if ((i + 1) % 10 == 0 && pts < 25)
                        targetPeriodMs += 150;

                    double cooldownMs = Math.Max(220.0, targetPeriodMs - strokeElapsedMs);
                    totalMs += cooldownMs + avgHumanCooldownJitterMs + amortizedMicroPauseMs;
                }
                else
                {
                    double baseCd = Math.Max(0, settings.ClickDelayMs);
                    double cd = isHumanize ? baseCd * (0.975 + 0.10 * strength) : baseCd;
                    totalMs += cd + amortizedMicroPauseMs;
                }
            }
        }

        return TimeSpan.FromMilliseconds(Math.Max(0.0, totalMs));
    }

    public static TimeSpan EstimateDrawDuration(
        IReadOnlyList<HumanStroke> strokes,
        DrawSettings settings,
        int layerCount = 1)
    {
        if (strokes is null || strokes.Count == 0)
            return TimeSpan.Zero;

        settings ??= new DrawSettings();
        var effective = settings.FreeDrawBypass
            ? EnforceFreeDrawMaxHumanStrokeLength(strokes, maxPointsPerStroke: 250)
            : strokes;

        if (effective.Count == 0)
            return TimeSpan.Zero;

        double strength = Math.Clamp(settings.HumanizeStrength, 0.1, 1.0);
        double delayScale = Math.Clamp(settings.HumanizeDelayScale, 0.5, 2.0);
        double baseStepMs = Math.Max(1000L, settings.IntervalTicks) / (double)TimeSpan.TicksPerMillisecond;
        double avgHumanStepFactor = (1.16 + 0.20 * strength) * delayScale;
        double avgHumanCooldownJitterMs = 0.5 * (45.0 + 75.0 * strength);
        double undoProb = Math.Clamp(settings.HumanizeUndoRealismPct, 0, 10) / 100.0;

        double totalMs = 240.0;
        int layers = Math.Max(1, layerCount);
        if (layers > 1)
        {
            double perLayerSwitchMs = Math.Max(50, settings.ColorSwitchDelayMs) + 360.0;
            totalMs += layers * perLayerSwitchMs;
        }

        // Account for state-cached Auto Brush Thickness & Transparency macro switches
        var (_, sizeSwitches, transpSwitches) = BrushToolHelper.CountPlanBrushSwitches(effective, settings);
        int totalToolMacros = sizeSwitches + transpSwitches;
        if (totalToolMacros > 0)
        {
            double perMacroMs = 450.0 + Math.Clamp(settings.BrushSwitchDelayMs, 50, 1500);
            totalMs += totalToolMacros * perMacroMs;
        }

        for (int i = 0; i < effective.Count; i++)
        {
            var hs = effective[i];
            int pts = hs.Points.Count;
            if (pts == 0) continue;

            double speedMul = Math.Clamp(hs.SpeedMultiplier > 0 ? hs.SpeedMultiplier : 1.0, 0.4, 2.5);
            double strokeStepMs = (baseStepMs / speedMul) * avgHumanStepFactor;
            double strokeElapsedMs = 125.0 + pts * strokeStepMs;
            totalMs += strokeElapsedMs;

            if (undoProb > 0.0 && hs.Tier == StrokeTier.MacroStructure && pts >= 6)
            {
                double undoExtraMs = strokeElapsedMs + 325.0 + 125.0 + (settings.FreeDrawBypass ? 450.0 : 120.0);
                totalMs += undoProb * undoExtraMs;
            }

            if (i + 1 < effective.Count)
            {
                var next = effective[i + 1];
                bool zoneChanged = next.RegionClusterId != hs.RegionClusterId;
                double humanGapMs = (zoneChanged ? 280.0 : 37.5) * delayScale;

                if (settings.FreeDrawBypass)
                {
                    int targetPeriodMs = Math.Max(Math.Max(0, settings.ClickDelayMs), 1000);
                    if ((i + 1) % 10 == 0 && pts < 25)
                        targetPeriodMs += 150;

                    double bypassFloor = Math.Max(220.0, targetPeriodMs - strokeElapsedMs) + avgHumanCooldownJitterMs;
                    totalMs += Math.Max(bypassFloor, humanGapMs);
                }
                else
                {
                    double baseCd = Math.Max(0, settings.ClickDelayMs) * (0.975 + 0.10 * strength);
                    totalMs += Math.Max(baseCd, humanGapMs);
                }
            }
        }

        return TimeSpan.FromMilliseconds(Math.Max(0.0, totalMs));
    }

    public static string FormatDuration(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
            return "0s";

        int totalSeconds = Math.Max(1, (int)Math.Round(duration.TotalSeconds));
        int hours = totalSeconds / 3600;
        int minutes = (totalSeconds % 3600) / 60;
        int seconds = totalSeconds % 60;

        if (hours > 0)
            return minutes > 0 ? $"{hours}h {minutes}m" : $"{hours}h";
        if (minutes > 0)
            return seconds > 0 ? $"{minutes}m {seconds}s" : $"{minutes}m";
        return $"{seconds}s";
    }

    public static List<Vector2> BuildHumanizedArc(
        Vector2 from,
        Vector2 to,
        double strength = 0.5,
        Random? rng = null,
        bool allowOvershoot = true)
    {
        var delta = to - from;
        float dist = delta.Length();
        if (dist < 1f)
            return new List<Vector2> { from, to };

        var rand = rng ?? Random.Shared;
        double s = Math.Clamp(strength, 0.1, 1.0);
        int steps = Math.Clamp((int)Math.Round(7.0 + dist / 35.0), 8, 20);

        Vector2 perp = new(-delta.Y / dist, delta.X / dist);
        float sign = rand.Next(2) == 0 ? 1f : -1f;

        float minFraction = 0.07f + 0.06f * (float)s;
        float maxFraction = 0.13f + 0.17f * (float)s;
        float fraction = minFraction + (float)rand.NextDouble() * (maxFraction - minFraction);
        float maxAbsOffset = 20f + 55f * (float)s;
        float offset = MathF.Min(dist * fraction, maxAbsOffset);

        // Cubic wrist-arc Bezier with optional Fitts's Law terminal submovement overshoot & visual homing
        float along1 = 0.24f + (float)rand.NextDouble() * 0.12f;
        Vector2 c1 = Vector2.Lerp(from, to, along1) + perp * (sign * offset);

        bool doOvershoot = allowOvershoot && dist >= 45f && rand.NextDouble() < (0.45 + 0.30 * s);
        float along2 = doOvershoot
            ? (1.035f + (float)rand.NextDouble() * (0.025f + 0.030f * (float)s))
            : (0.68f + (float)rand.NextDouble() * 0.14f);
        float perp2Scale = doOvershoot
            ? (0.22f + (float)rand.NextDouble() * 0.28f)
            : (0.42f + (float)rand.NextDouble() * 0.30f);
        Vector2 c2 = Vector2.Lerp(from, to, along2) + perp * (sign * offset * perp2Scale);

        var arc = new List<Vector2>(steps + 1) { from };
        for (int i = 1; i < steps; i++)
        {
            float u = i / (float)steps;
            // Asymmetric minimum-jerk velocity profile: brisk ballistic launch, longer gentle homing tail
            float uw = MathF.Pow(u, 0.86f);
            float t = uw * uw * uw * (10f + uw * (-15f + 6f * uw));
            float omt = 1f - t;
            float omt2 = omt * omt;
            float t2 = t * t;
            Vector2 pt = (omt2 * omt) * from
                       + (3f * omt2 * t) * c1
                       + (3f * omt * t2) * c2
                       + (t2 * t) * to;
            arc.Add(pt);
        }
        arc.Add(to);
        return arc;
    }

    private static float NextGaussian(Random rand)
    {
        double u1 = Math.Max(1e-7, 1.0 - rand.NextDouble());
        double u2 = rand.NextDouble();
        return (float)(Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2));
    }

    public static List<Vector2> HumanizeStrokePath(
        IReadOnlyList<Vector2> stroke,
        double strength = 0.5,
        Random? rng = null,
        double jitterScale = 1.0)
    {
        if (stroke is null || stroke.Count == 0)
            return new List<Vector2>();
        double jScale = Math.Clamp(jitterScale, 0.0, 2.0);
        if (stroke.Count <= 2 || jScale <= 0.001)
            return new List<Vector2>(stroke);

        int count = stroke.Count;

        // Step A: Corner-preserving pixel-staircase fairing (uses a 2-step macro chord so 1-px diagonal staircases smooth out while true geometric corners stay crisp)
        var basePts = new Vector2[count];
        basePts[0] = stroke[0];
        basePts[count - 1] = stroke[count - 1];
        for (int i = 1; i < count - 1; i++)
        {
            Vector2 vIn = stroke[i] - stroke[Math.Max(0, i - 2)];
            Vector2 vOut = stroke[Math.Min(count - 1, i + 2)] - stroke[i];
            float lenIn = vIn.Length();
            float lenOut = vOut.Length();
            double macroCf = (lenIn > 1e-4f && lenOut > 1e-4f)
                ? (1.0 - Math.Clamp(Vector2.Dot(vIn / lenIn, vOut / lenOut), -1f, 1f)) * 0.5
                : 0.0;

            if (macroCf < 0.38
                && Vector2.Distance(stroke[i - 1], stroke[i]) <= 2.5f
                && Vector2.Distance(stroke[i], stroke[i + 1]) <= 2.5f)
            {
                basePts[i] = 0.22f * stroke[i - 1] + 0.56f * stroke[i] + 0.22f * stroke[i + 1];
            }
            else
            {
                basePts[i] = stroke[i];
            }
        }

        float[] cumLen = new float[count];
        cumLen[0] = 0f;
        for (int i = 1; i < count; i++)
            cumLen[i] = cumLen[i - 1] + Vector2.Distance(basePts[i - 1], basePts[i]);

        float totalLen = cumLen[count - 1];
        if (totalLen < 2f)
            return new List<Vector2>(basePts);

        var rand = rng ?? Random.Shared;
        double s = Math.Clamp(strength, 0.1, 1.0);
        float lenScale = MathF.Min(1f, totalLen / 18f);
        float baseAmp = (float)((0.34 + 0.98 * s) * jScale) * (0.82f + 0.18f * (float)rand.NextDouble()) * lenScale;

        // Step B: Non-periodic Ornstein-Uhlenbeck postural wrist drift + 3-band inharmonic physiological micro-tremor
        float[] ou = new float[count];
        float state = 0f;
        for (int i = 1; i < count - 1; i++)
        {
            state = 0.88f * state + 0.30f * NextGaussian(rand);
            ou[i] = state;
        }
        // 3 passes of 3-tap Bartlett smoothing ensure C1 smoothness with zero jagged steps
        float[] ouTmp = new float[count];
        for (int pass = 0; pass < 3; pass++)
        {
            ouTmp[0] = 0f;
            ouTmp[count - 1] = 0f;
            for (int i = 1; i < count - 1; i++)
                ouTmp[i] = 0.25f * ou[i - 1] + 0.50f * ou[i] + 0.25f * ou[i + 1];
            Array.Copy(ouTmp, ou, count);
        }
        float maxOu = 0f;
        for (int i = 1; i < count - 1; i++)
        {
            float a = MathF.Abs(ou[i]);
            if (a > maxOu) maxOu = a;
        }
        if (maxOu > 1e-4f)
        {
            float inv = 1f / maxOu;
            for (int i = 1; i < count - 1; i++)
                ou[i] *= inv;
        }

        float cycles = Math.Clamp(totalLen / 115f, 0.70f, 2.8f);
        float sign = rand.Next(2) == 0 ? 1f : -1f;
        float phase1 = (float)(rand.NextDouble() * Math.PI * 2.0);
        float phase2 = (float)(rand.NextDouble() * Math.PI * 2.0);
        float phase3 = (float)(rand.NextDouble() * Math.PI * 2.0);

        var result = new List<Vector2>(count) { stroke[0] };
        for (int i = 1; i < count - 1; i++)
        {
            Vector2 tangent = basePts[i + 1] - basePts[i - 1];
            float tLen = tangent.Length();
            if (tLen < 1e-4f)
            {
                tangent = basePts[i] - basePts[i - 1];
                tLen = tangent.Length();
            }
            if (tLen < 1e-4f)
            {
                tangent = basePts[i + 1] - basePts[i];
                tLen = tangent.Length();
            }
            if (tLen < 1e-4f)
            {
                result.Add(basePts[i]);
                continue;
            }

            Vector2 perp = new(-tangent.Y / tLen, tangent.X / tLen);
            float u = cumLen[i] / totalLen;
            float envelope = MathF.Pow(MathF.Sin(MathF.PI * u), 0.85f);
            float wave = Math.Clamp(
                0.36f * ou[i]
                + 0.16f * sign
                + 0.28f * MathF.Sin(2f * MathF.PI * cycles * u + phase1)
                + 0.13f * MathF.Sin(2f * MathF.PI * (cycles * 1.732f) * u + phase2)
                + 0.07f * MathF.Sin(2f * MathF.PI * (cycles * 2.879f) * u + phase3),
                -1f, 1f);

            result.Add(basePts[i] + perp * (baseAmp * envelope * wave));
        }

        result.Add(stroke[count - 1]);
        return result;
    }

    public static double[] ComputeAnticipatoryCurvatureProfile(IReadOnlyList<Vector2> stroke)
    {
        if (stroke is null || stroke.Count == 0)
            return Array.Empty<double>();

        int n = stroke.Count;
        var raw = new double[n];
        for (int i = 1; i < n - 1; i++)
            raw[i] = ComputeCornerFactor(stroke, i);

        // Asymmetric Two-Thirds Power Law lookahead kernel: eyes anticipate corners 1..4 pts ahead, accelerate out 1..2 pts after
        int[] offsets = { -2, -1, 0, 1, 2, 3, 4 };
        double[] weights = { 0.07, 0.15, 0.30, 0.21, 0.14, 0.08, 0.05 };

        var profile = new double[n];
        for (int i = 0; i < n; i++)
        {
            double sum = 0.0;
            double wSum = 0.0;
            for (int k = 0; k < offsets.Length; k++)
            {
                int idx = i + offsets[k];
                if (idx >= 0 && idx < n)
                {
                    sum += raw[idx] * weights[k];
                    wSum += weights[k];
                }
            }
            double blended = wSum > 0.0 ? sum / wSum : 0.0;
            profile[i] = Math.Clamp(Math.Max(blended, raw[i] * 0.78), 0.0, 1.0);
        }

        return profile;
    }

    public static long[] BuildHumanStrokeStepDelays(
        IReadOnlyList<Vector2> stroke,
        long baseDelayTicks,
        double strength = 0.5,
        double delayScale = 1.0,
        Random? rng = null)
    {
        if (stroke is null || stroke.Count == 0)
            return Array.Empty<long>();

        int n = stroke.Count;
        var delays = new long[n];
        if (baseDelayTicks <= 0)
            return delays;

        var rand = rng ?? Random.Shared;
        double s = Math.Clamp(strength, 0.1, 1.0);
        double dScale = Math.Clamp(delayScale, 0.5, 2.0);
        double[] curvature = ComputeAnticipatoryCurvatureProfile(stroke);

        // Stroke-length biomechanics: short precision strokes (<22 pts) are drawn slower/more carefully than long sweeps
        double lengthTempo = n < 22
            ? 1.10 + 0.08 * s * (1.0 - n / 22.0)
            : (n > 85 ? Math.Max(0.88, 1.0 - 0.08 * s) : 1.0);
        // Subtle stroke-to-stroke personal tempo fluctuation
        double strokeTempo = lengthTempo * (0.94 + rand.NextDouble() * 0.12);

        // AR(1) autocorrelated muscle momentum state (smooth continuous tempo drift, not per-ms white noise)
        double momentum = (rand.NextDouble() + rand.NextDouble() - 1.0) * (0.12 + 0.08 * s);
        double noiseScale = 0.14 + 0.10 * s;

        for (int i = 0; i < n; i++)
        {
            double u = n <= 1 ? 0.5 : i / (double)(n - 1);
            // Asymmetric human wrist velocity profile: peak flow around u=0.44, gentle hesitation at launch & controlled brake into stop
            double distFromPeak = u < 0.44 ? (0.44 - u) / 0.44 : (u - 0.44) / 0.56;
            double edgeFactor = distFromPeak * distFromPeak;

            double tri = rand.NextDouble() + rand.NextDouble() - 1.0;
            momentum = 0.84 * momentum + 0.16 * (tri * noiseScale);

            double midMul = 1.02 + 0.08 * s;
            double edgeAdd = (0.34 + 0.34 * s) * edgeFactor;
            double cornerAdd = (0.32 + 0.48 * s) * curvature[i];

            double totalMul = Math.Clamp((midMul + edgeAdd + cornerAdd) * (1.0 + momentum) * strokeTempo * dScale, 0.45, 4.5);
            delays[i] = Math.Max(500L, (long)Math.Round(baseDelayTicks * totalMul));
        }

        return delays;
    }

    public static double ComputeCornerFactor(IReadOnlyList<Vector2> stroke, int index)
    {
        if (stroke is null || index <= 0 || index >= stroke.Count - 1)
            return 0.0;

        Vector2 v1 = stroke[index] - stroke[index - 1];
        Vector2 v2 = stroke[index + 1] - stroke[index];
        float len1 = v1.Length();
        float len2 = v2.Length();
        if (len1 < 1e-4f || len2 < 1e-4f)
            return 0.0;

        float dot = Math.Clamp(Vector2.Dot(v1 / len1, v2 / len2), -1f, 1f);
        return (1.0 - dot) * 0.5;
    }

    public static long ComputeHumanStepDelayTicks(
        long baseDelayTicks,
        int stepIndex,
        int totalSteps,
        double cornerFactor,
        double strength = 0.5,
        Random? rng = null,
        double delayScale = 1.0)
    {
        if (baseDelayTicks <= 0)
            return 0L;

        var rand = rng ?? Random.Shared;
        double s = Math.Clamp(strength, 0.1, 1.0);
        double dScale = Math.Clamp(delayScale, 0.5, 2.0);
        double corner = Math.Clamp(cornerFactor, 0.0, 1.0);
        double u = totalSteps <= 1
            ? 0.5
            : Math.Clamp(stepIndex / (double)(totalSteps - 1), 0.0, 1.0);

        // Asymmetric bell-curve speed profile: peak flow slightly before midpoint (u=0.44), natural launch & landing slowdown
        double distFromPeak = u < 0.44 ? (0.44 - u) / 0.44 : (u - 0.44) / 0.56;
        double edgeFactor = distFromPeak * distFromPeak;

        double midMul = 1.05 + 0.08 * s;
        double edgeAdd = (0.35 + 0.35 * s) * edgeFactor;
        double cornerAdd = (0.28 + 0.42 * s) * corner;

        // Triangular jitter centered at 0 (~+/-20% natural variance)
        double jitterRange = 0.14 + 0.12 * s;
        double tri = rand.NextDouble() + rand.NextDouble() - 1.0;
        double jitterMul = 1.0 + tri * jitterRange;

        double totalMul = Math.Clamp((midMul + edgeAdd + cornerAdd) * jitterMul * dScale, 0.45, 4.5);
        return Math.Max(500L, (long)Math.Round(baseDelayTicks * totalMul));
    }

    public static List<List<Vector2>> HumanizeStrokeOrderAndSegmentation(
        IReadOnlyList<List<Vector2>> strokes,
        double strength = 0.5,
        Random? rng = null)
    {
        if (strokes is null || strokes.Count == 0)
            return new List<List<Vector2>>();

        var rand = rng ?? Random.Shared;
        double s = Math.Clamp(strength, 0.1, 1.0);

        // 1. Split overly long robotic sweeps into natural medium segments (overlap 1 pt for zero gaps)
        int baseChunkPts = (int)Math.Round(240.0 - 110.0 * s);
        int splitThreshold = (int)Math.Round(baseChunkPts * 1.2);
        const int minSegPts = 40;

        var segments = new List<List<Vector2>>(strokes.Count);
        foreach (var raw in strokes)
        {
            if (raw is null || raw.Count == 0) continue;

            if (raw.Count <= splitThreshold)
            {
                segments.Add(new List<Vector2>(raw));
                continue;
            }

            int start = 0;
            while (start < raw.Count)
            {
                int remaining = raw.Count - start;
                if (remaining <= splitThreshold)
                {
                    segments.Add(raw.GetRange(start, remaining));
                    break;
                }

                int targetLen = Math.Max(minSegPts, (int)Math.Round(baseChunkPts * (0.75 + rand.NextDouble() * 0.50)));
                int idealCut = start + targetLen;
                if (raw.Count - idealCut < minSegPts)
                {
                    segments.Add(raw.GetRange(start, remaining));
                    break;
                }

                int searchLo = Math.Max(start + minSegPts, idealCut - 14);
                int searchHi = Math.Min(raw.Count - minSegPts, idealCut + 14);
                int bestCut = idealCut;
                double bestCorner = 0.35;
                for (int k = searchLo; k <= searchHi; k++)
                {
                    double cf = ComputeCornerFactor(raw, k);
                    if (cf > bestCorner)
                    {
                        bestCorner = cf;
                        bestCut = k;
                    }
                }

                segments.Add(raw.GetRange(start, bestCut - start + 1));
                start = bestCut; // 1-point overlap keeps strokes seamless
            }
        }

        if (segments.Count == 0)
            return segments;

        // Helper: right-handed ergonomic stroke direction prefers pulling top-to-bottom & left-to-right
        static bool ShouldPreferReversedForErgonomics(List<Vector2> stroke, double strengthVal, Random rnd)
        {
            if (stroke.Count < 2) return false;
            Vector2 span = stroke[^1] - stroke[0];
            if (span.LengthSquared() < 9f)
                return rnd.NextDouble() < 0.25;
            float ergScore = span.Y * 0.65f + span.X * 0.35f;
            bool forwardIsErgonomic = ergScore >= 0f;
            double followErgonomicProb = 0.74 + 0.10 * strengthVal;
            return forwardIsErgonomic
                ? rnd.NextDouble() > followErgonomicProb
                : rnd.NextDouble() < followErgonomicProb;
        }

        if (segments.Count == 1)
        {
            if (ShouldPreferReversedForErgonomics(segments[0], s, rand))
                segments[0].Reverse();
            return segments;
        }

        // 2. Pick starting stroke among the top 3 longest (weighted toward longest)
        var rankedStarts = Enumerable.Range(0, segments.Count)
            .OrderByDescending(i => segments[i].Count)
            .Take(Math.Min(3, segments.Count))
            .ToArray();

        int firstIdx = PickWeightedIndex(rankedStarts, s, rand);
        var used = new bool[segments.Count];
        used[firstIdx] = true;

        var firstStroke = segments[firstIdx];
        if (ShouldPreferReversedForErgonomics(firstStroke, s, rand))
            firstStroke.Reverse();

        var ordered = new List<List<Vector2>>(segments.Count) { firstStroke };
        Vector2 curEnd = firstStroke[^1];
        Vector2 regionAnchor = 0.5f * (firstStroke[0] + firstStroke[^1]);

        // 3. Spatial attention clustering + ergonomic pull direction ordering
        for (int step = 1; step < segments.Count; step++)
        {
            int idx0 = -1, idx1 = -1, idx2 = -1;
            float score0 = float.MaxValue, score1 = float.MaxValue, score2 = float.MaxValue;
            float rawD0 = float.MaxValue, rawD1 = float.MaxValue, rawD2 = float.MaxValue;
            bool rev0 = false, rev1 = false, rev2 = false;

            for (int i = 0; i < segments.Count; i++)
            {
                if (used[i]) continue;
                var cand = segments[i];
                float dStartSq = Vector2.DistanceSquared(curEnd, cand[0]);
                float dEndSq = Vector2.DistanceSquared(curEnd, cand[^1]);
                float dStart = MathF.Sqrt(dStartSq);
                float dEnd = MathF.Sqrt(dEndSq);
                bool prefRev = dEnd < dStart;
                float bestDist = prefRev ? dEnd : dStart;

                // Blend cursor proximity + focal-region cohesion + subtle structural length priority inside local cluster
                Vector2 mid = 0.5f * (cand[0] + cand[^1]);
                float anchorDist = Vector2.Distance(regionAnchor, mid);
                float lenBonus = bestDist < 85f ? MathF.Min(18f, cand.Count * 0.14f) : 0f;
                float combinedScore = bestDist + 0.22f * anchorDist - lenBonus;

                if (combinedScore < score0)
                {
                    idx2 = idx1; score2 = score1; rawD2 = rawD1; rev2 = rev1;
                    idx1 = idx0; score1 = score0; rawD1 = rawD0; rev1 = rev0;
                    idx0 = i; score0 = combinedScore; rawD0 = bestDist; rev0 = prefRev;
                }
                else if (combinedScore < score1)
                {
                    idx2 = idx1; score2 = score1; rawD2 = rawD1; rev2 = rev1;
                    idx1 = i; score1 = combinedScore; rawD1 = bestDist; rev1 = prefRev;
                }
                else if (combinedScore < score2)
                {
                    idx2 = i; score2 = combinedScore; rawD2 = bestDist; rev2 = prefRev;
                }
            }

            if (idx0 < 0) break;

            float maxLocalDist = MathF.Max(48f, rawD0 * 2.8f);
            int candCount = 1;
            if (idx1 >= 0 && rawD1 <= maxLocalDist) candCount = 2;
            if (candCount == 2 && idx2 >= 0 && rawD2 <= maxLocalDist) candCount = 3;

            int chosenSlot = PickWeightedSlot(candCount, s, rand);
            int chosenIdx = chosenSlot == 0 ? idx0 : (chosenSlot == 1 ? idx1 : idx2);
            bool chosenRev = chosenSlot == 0 ? rev0 : (chosenSlot == 1 ? rev1 : rev2);

            used[chosenIdx] = true;
            var chosen = segments[chosenIdx];

            // Apply ergonomic wrist-pull direction preference when endpoints are comparably distant or after a jump
            if (chosen.Count >= 2)
            {
                float ds = Vector2.Distance(curEnd, chosen[0]);
                float de = Vector2.Distance(curEnd, chosen[^1]);
                float nearDist = MathF.Min(ds, de);
                if (MathF.Abs(ds - de) < 28f || nearDist > 50f)
                {
                    chosenRev = ShouldPreferReversedForErgonomics(chosen, s, rand);
                }
                else if (Vector2.Distance(chosen[0], chosen[^1]) < 150f && rand.NextDouble() < (0.10 + 0.14 * s))
                {
                    chosenRev = !chosenRev;
                }
            }

            if (chosenRev)
                chosen.Reverse();

            ordered.Add(chosen);
            curEnd = chosen[^1];
            Vector2 chosenMid = 0.5f * (chosen[0] + chosen[^1]);
            regionAnchor = Vector2.Distance(regionAnchor, chosenMid) > 110f
                ? chosenMid
                : Vector2.Lerp(regionAnchor, chosenMid, 0.35f);
        }

        return ordered;
    }

    public static int ComputeEffectiveStrokeCooldownMs(
        DrawSettings settings,
        int strokePointCount,
        double strokeElapsedMs,
        int strokeIndex,
        Random? rng = null)
    {
        settings ??= new DrawSettings();
        int baseCooldown = Math.Max(0, settings.ClickDelayMs);
        bool isHumanize = settings.Mode == DrawMode.Humanize;
        double strength = Math.Clamp(settings.HumanizeStrength, 0.1, 1.0);
        var rand = isHumanize ? (rng ?? Random.Shared) : null;

        if (!settings.FreeDrawBypass)
        {
            if (!isHumanize || baseCooldown == 0)
                return baseCooldown;

            double jittered = baseCooldown * (0.85 + rand!.NextDouble() * (0.25 + 0.20 * strength));
            return Math.Max(0, (int)Math.Round(jittered));
        }

        // Wall-clock Free Draw rate pacing:
        // Maintain the safe classic <= 1 line/sec submission period (targetPeriodMs >= 1000 ms)
        // by deducting time already spent drawing this stroke, while keeping a safe >= 220 ms
        // post-LeftUp floor so Roblox cleanly commits every stroke before the next begins.
        const int minPostUpFloorMs = 220;
        int targetPeriodMs = Math.Max(baseCooldown, 1000);

        // Gentle rolling-bucket breather every 10th tiny stroke
        if (strokeIndex >= 0 && (strokeIndex + 1) % 10 == 0 && strokePointCount < 25)
        {
            targetPeriodMs += 150;
        }

        double elapsed = Math.Max(0.0, strokeElapsedMs);
        int remainingMs = (int)Math.Ceiling(targetPeriodMs - elapsed);
        int effectiveCooldown = Math.Max(minPostUpFloorMs, remainingMs);

        if (!isHumanize)
            return effectiveCooldown;

        // Humanize mode adds light positive jitter strictly at or above the safe wall-clock floor
        double extraJitter = rand!.NextDouble() * (45.0 + 75.0 * strength);
        return effectiveCooldown + (int)Math.Round(extraJitter);
    }

    public static List<List<Vector2>> EnforceFreeDrawMaxStrokeLength(
        IReadOnlyList<List<Vector2>> strokes,
        int maxPointsPerStroke = 250)
    {
        if (strokes is null || strokes.Count == 0)
            return new List<List<Vector2>>();

        int maxPts = Math.Max(2, maxPointsPerStroke);
        int minTail = Math.Min(30, maxPts / 3);
        var result = new List<List<Vector2>>(strokes.Count);

        foreach (var stroke in strokes)
        {
            if (stroke is null || stroke.Count == 0) continue;

            if (stroke.Count <= maxPts)
            {
                result.Add(new List<Vector2>(stroke));
                continue;
            }

            int start = 0;
            while (start < stroke.Count)
            {
                int remaining = stroke.Count - start;
                if (remaining <= maxPts)
                {
                    result.Add(stroke.GetRange(start, remaining));
                    break;
                }

                // Avoid leaving a tiny stub segment at the end by balancing the final two pieces
                int take = maxPts;
                if (remaining <= (2 * maxPts - 1) && (remaining - (maxPts - 1)) < minTail)
                {
                    take = (remaining + 1) / 2;
                }

                result.Add(stroke.GetRange(start, take));
                start += take - 1; // 1-point overlap keeps split lines visually connected
            }
        }

        return result;
    }

    private static int PickWeightedSlot(int count, double strength, Random rand)
    {
        if (count <= 1) return 0;

        double w0 = 0.62 - 0.14 * strength;
        double w1 = 0.26 + 0.08 * strength;
        double w2 = count >= 3 ? (0.12 + 0.06 * strength) : 0.0;
        double total = w0 + w1 + w2;
        double roll = rand.NextDouble() * total;

        if (roll < w0) return 0;
        if (roll < w0 + w1 || count < 3) return 1;
        return 2;
    }

    private static int PickWeightedIndex(int[] indices, double strength, Random rand) =>
        indices[PickWeightedSlot(indices.Length, strength, rand)];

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
        bool manageHotkeys = true,
        Action<DrawProgress>? onProgress = null,
        Action<int, int>? onStrokeCompleted = null,
        BrushToolState? brushState = null,
        SKBitmap? luminanceSource = null)
    {
        if (manageHotkeys)
        {
            if (IsRunning) return false;
            IsRunning = true;
            IsPaused = false;
            _haltRequested = false;
            SkipCurrentLayerRequested = false;
            NativeInput.KeyReleased += OnGlobalKeyReleased;
        }

        try
        {
            string prefix = string.IsNullOrEmpty(layerHeader) ? "" : $"{layerHeader}\n";
            string headline = string.IsNullOrEmpty(layerHeader) ? "Drawing" : layerHeader;

            if (manageHotkeys)
            {
                await NativeInput.WaitMs(160);
            }

            // Ensure target game window is foregrounded right before strokes start
            NativeInput.FocusWindowAt((int)origin.X + maskBitmap.Width / 2, (int)origin.Y + maskBitmap.Height / 2);
            await NativeInput.WaitMs(40);

            onStatus?.Invoke($"{prefix}Planning strokes...");
            bool isHumanize = settings.Mode == DrawMode.Humanize;
            double strength = Math.Clamp(settings.HumanizeStrength, 0.1, 1.0);
            Random? rng = isHumanize ? new Random() : null;

            // v2.3 Artist-Grade Humanize path (Bot mode stays 100% untouched below)
            if (isHumanize)
            {
                List<HumanStroke> humanPlan;
                if (!isColorMask)
                {
                    humanPlan = BuildHumanizedMonoPlan(maskBitmap, settings, rng, luminanceSource);
                }
                else
                {
                    byte[,] layerMask = ScanMask(maskBitmap, isColorMask: true);
                    int minLen = Math.Clamp(settings.HumanizeMinContourLength, 1, 50);
                    double jScale = Math.Clamp(settings.HumanizeJitterScale, 0.0, 2.0);
                    var rawChains = LineartExtractor.ExtractCenterlineSkeleton(layerMask, minContourLength: minLen);
                    if (rawChains.Count == 0)
                    {
                        rawChains = GenerateDfsStrokes(
                            layerMask,
                            minChunkPixels: Math.Max(1, settings.MinChunkPixels),
                            edgeOnly: false,
                            smartStitch: settings.SmartStitchStrokes,
                            maxStitchGapPx: Math.Clamp(settings.MaxStitchGapPx, 0, 4));
                    }
                    var csi = CsiCurveFitter.FitCsiStrokes(rawChains, strength, jScale, maxStrokeLengthPx: 450, rng: rng, splitAtCorners: false);
                    humanPlan = ArtistChoreographer.ChoreographStrokes(
                        csi,
                        maskBitmap.Width,
                        maskBitmap.Height,
                        strength,
                        includeGesturePass: settings.HumanizeGesturePass,
                        rng: rng,
                        connectedFormOrder: true,
                        manualStartAnchorPx: ResolveManualStartAnchorPx(settings, maskBitmap.Width, maskBitmap.Height));
                    BrushToolHelper.AssignBrushTargets(humanPlan, settings);
                    CoalesceZoneBrushTargets(humanPlan, settings);
                }

                var activeBrushState = brushState ?? new BrushToolState();
                bool completedHuman = await DrawHumanStrokesAsync(
                    humanPlan,
                    origin,
                    settings,
                    layerHeader: layerHeader,
                    onStatus: onStatus,
                    manageHotkeys: false,
                    onProgress: manageHotkeys ? onProgress : null,
                    onStrokeCompleted: onStrokeCompleted,
                    canvasWidth: maskBitmap.Width,
                    canvasHeight: maskBitmap.Height,
                    brushState: activeBrushState);

                if (manageHotkeys && completedHuman && !_haltRequested && !SkipCurrentLayerRequested && activeBrushState.TotalSwitchCount > 0)
                {
                    await BrushToolHelper.ExecuteBrushSwitchAsync(
                        settings.TierSizeSecondary,
                        0,
                        settings,
                        activeBrushState,
                        isHumanize: true,
                        strength,
                        rng,
                        shouldStop: () => _haltRequested || SkipCurrentLayerRequested,
                        isPaused: () => IsPaused,
                        onStatus: onStatus,
                        statusPrefix: prefix);
                }

                return completedHuman;
            }

            int minPx = isColorMask ? settings.MinChunkPixels : Math.Max(1, settings.MinChunkPixels / 2);
            double jitterScale = Math.Clamp(settings.HumanizeJitterScale, 0.0, 2.0);
            double delayScale = Math.Clamp(settings.HumanizeDelayScale, 0.5, 2.0);
            int minContourLen = Math.Clamp(settings.HumanizeMinContourLength, 1, 50);

            List<List<Vector2>> strokes;
            if (!isColorMask && isHumanize && settings.HumanizeCannySketch)
            {
                var rawContours = ExtractAutoCannyContours(maskBitmap, sigma: 0.33, minContourLength: minContourLen);
                strokes = HumanizeStrokeOrderAndSegmentation(rawContours, strength, rng);
            }
            else
            {
                strokes = BuildStrokes(
                    maskBitmap,
                    isColorMask,
                    settings.Algorithm,
                    minPx,
                    settings.ScanlineStep,
                    settings.Mode,
                    strength,
                    rng,
                    settings.SmartStitchStrokes,
                    Math.Clamp(settings.MaxStitchGapPx, 0, 4),
                    contourFirst: isHumanize && settings.HumanizeContourFirst,
                    minContourLength: isHumanize ? minContourLen : 1);
            }

            if (settings.FreeDrawBypass)
                strokes = EnforceFreeDrawMaxStrokeLength(strokes, maxPointsPerStroke: 250);

            var singleRunSw = Stopwatch.StartNew();
            double singleBaselineSecPerStroke = strokes.Count > 0
                ? EstimateDrawDuration(strokes.Select(s => s.Count), settings, layerCount: 1).TotalSeconds / strokes.Count
                : 1.0;

            long baseStepTicks = Math.Max(1000L, settings.IntervalTicks);
            int strokesSincePause = 0;
            int nextMicroPauseAt = isHumanize ? rng!.Next(18, 31) : int.MaxValue;

            for (int sIdx = 0; sIdx < strokes.Count; sIdx++)
            {
                if (_haltRequested || SkipCurrentLayerRequested) break;

                var rawStroke = strokes[sIdx];
                if (rawStroke.Count == 0) continue;

                var stroke = isHumanize
                    ? HumanizeStrokePath(rawStroke, strength, rng, jitterScale)
                    : rawStroke;

                long[]? humanStepDelays = isHumanize
                    ? BuildHumanStrokeStepDelays(stroke, baseStepTicks, strength, delayScale, rng)
                    : null;

                var sw = Stopwatch.StartNew();
                bool isDown = false;
                float lastJumpDist = 0f;
                int bypassSplitAt = isHumanize ? rng!.Next(7200, 8001) : 8000;

                for (int pIdx = 0; pIdx < stroke.Count; pIdx++)
                {
                    if (_haltRequested || SkipCurrentLayerRequested) break;

                    int x = isHumanize
                        ? (int)MathF.Round(origin.X + stroke[pIdx].X)
                        : (int)(origin.X + stroke[pIdx].X);
                    int y = isHumanize
                        ? (int)MathF.Round(origin.Y + stroke[pIdx].Y)
                        : (int)(origin.Y + stroke[pIdx].Y);

                    if (pIdx == 0 || pIdx == stroke.Count - 1 || pIdx % 25 == 0)
                    {
                        string detail = $"Stroke {sIdx + 1}/{strokes.Count} · Pt {pIdx + 1}/{stroke.Count}";
                        onStatus?.Invoke($"{prefix}Stroke {sIdx + 1}/{strokes.Count}\nPoint {pIdx + 1}/{stroke.Count}");
                        if (manageHotkeys && onProgress is not null)
                        {
                            double pct = strokes.Count > 0 ? Math.Clamp((sIdx + (pIdx + 1) / (double)stroke.Count) * 100.0 / strokes.Count, 0.0, 100.0) : 100.0;
                            double secPerStroke = sIdx >= 3
                                ? (singleRunSw.Elapsed.TotalSeconds / sIdx) * 0.7 + singleBaselineSecPerStroke * 0.3
                                : singleBaselineSecPerStroke;
                            double remSec = Math.Max(0.0, (strokes.Count - sIdx) * secPerStroke);
                            onProgress.Invoke(new DrawProgress
                            {
                                Percent = pct,
                                Headline = headline,
                                Detail = detail,
                                RemainingEta = FormatDuration(TimeSpan.FromSeconds(remSec))
                            });
                        }
                    }

                    if (!isDown)
                    {
                        isDown = true;
                        Vector2 curPos = NativeInput.MousePos;
                        Vector2 targetPos = new(x, y);

                        if (isHumanize)
                        {
                            float dist = Vector2.Distance(curPos, targetPos);
                            lastJumpDist = dist;
                            var arc = BuildHumanizedArc(curPos, targetPos, strength, rng, allowOvershoot: settings.HumanizeOvershoot);
                            int subSteps = dist < 25f ? 1 : (dist < 100f ? 2 : 3);
                            int totalMicro = Math.Max(1, (arc.Count - 1) * subSteps);
                            int microIdx = 0;

                            for (int i = 1; i < arc.Count && !_haltRequested && !SkipCurrentLayerRequested; i++)
                            {
                                Vector2 segStart = arc[i - 1];
                                Vector2 segEnd = arc[i];
                                for (int sub = 1; sub <= subSteps; sub++)
                                {
                                    if (_haltRequested || SkipCurrentLayerRequested) break;
                                    var pt = sub == subSteps
                                        ? segEnd
                                        : Vector2.Lerp(segStart, segEnd, sub / (float)subSteps);
                                    NativeInput.MoveTo((int)MathF.Round(pt.X), (int)MathF.Round(pt.Y));
                                    double u = totalMicro > 1 ? microIdx / (double)(totalMicro - 1) : 0.5;
                                    double homingSlow = u > 0.65 ? (u - 0.65) * 2.8 : (u < 0.25 ? (0.25 - u) * 1.6 : 0.0);
                                    long arcTick = (long)Math.Round((15_500.0 + 11_000.0 * homingSlow) * (0.88 + rng!.NextDouble() * 0.24));
                                    await NativeInput.WaitTicks(arcTick);
                                    microIdx++;
                                }
                            }

                            if (_haltRequested || SkipCurrentLayerRequested) break;

                            // Fitts's Law distance-adaptive visual aiming settle before pressing pen down
                            double aimSettleMs = dist < 20f
                                ? (6.0 + rng!.NextDouble() * 7.0)
                                : (dist < 100f ? (12.0 + rng!.NextDouble() * 12.0) : (22.0 + rng!.NextDouble() * 22.0));
                            NativeInput.MoveTo(x, y);
                            await NativeInput.WaitMs(aimSettleMs);
                            NativeInput.MouseDown(right: false);
                            await NativeInput.WaitMs(30.0 + rng.NextDouble() * 12.0);

                            // Tangential 1-px press-in along initial stroke direction (replaces robotic due-west x-1 tick)
                            int nudgeDx = 0, nudgeDy = 0;
                            if (stroke.Count >= 2)
                            {
                                Vector2 initDir = stroke[Math.Min(2, stroke.Count - 1)] - stroke[0];
                                float iLen = initDir.Length();
                                if (iLen > 0.25f)
                                {
                                    nudgeDx = (int)MathF.Round(initDir.X / iLen);
                                    nudgeDy = (int)MathF.Round(initDir.Y / iLen);
                                }
                            }
                            if (nudgeDx == 0 && nudgeDy == 0)
                            {
                                nudgeDx = rng.Next(2) == 0 ? 1 : -1;
                                nudgeDy = rng.Next(-1, 2);
                            }
                            NativeInput.MoveTo(Math.Max(0, x + nudgeDx), Math.Max(0, y + nudgeDy));
                            await NativeInput.WaitMs(5.0 + rng.NextDouble() * 4.0);
                            NativeInput.MoveTo(x, y);
                            await NativeInput.WaitMs(4.0 + rng.NextDouble() * 4.0);
                        }
                        else
                        {
                            // Adaptive smooth lerp: short 5-40 px hops take ~15-50 ms, long hops glide smoothly (~60-135 ms)
                            float dist = Vector2.Distance(curPos, targetPos);
                            int lerpSteps = dist < 2f
                                ? 2
                                : Math.Clamp((int)MathF.Round(5f + dist * 0.55f), 8, 75);

                            for (int i = 1; i <= lerpSteps; i++)
                            {
                                if (_haltRequested || SkipCurrentLayerRequested) break;
                                var pt = Vector2.Lerp(curPos, targetPos, i / (float)lerpSteps);
                                NativeInput.MoveTo((int)MathF.Round(pt.X), (int)MathF.Round(pt.Y));
                                await NativeInput.WaitTicks(18_000L);
                            }

                            if (_haltRequested || SkipCurrentLayerRequested) break;

                            // Classic reliable mouse-down settle (35 ms) + subtle 1px wake nudge for Roblox 60 Hz loop
                            NativeInput.MoveTo(x, y);
                            await NativeInput.WaitMs(10);
                            NativeInput.MouseDown(right: false);
                            await NativeInput.WaitMs(35);

                            NativeInput.MoveTo(Math.Max(0, x - 1), y);
                            await NativeInput.WaitMs(6);
                            NativeInput.MoveTo(x, y);
                            await NativeInput.WaitMs(6);
                        }
                    }
                    else if (settings.FreeDrawBypass && pIdx % bypassSplitAt == 0)
                    {
                        NativeInput.MouseUp(right: false);
                        await NativeInput.WaitMs(isHumanize ? (18.0 + rng!.NextDouble() * 6.0) : 20.0);
                        NativeInput.MouseDown(right: false);
                        await NativeInput.WaitMs(isHumanize ? (32.0 + rng!.NextDouble() * 10.0) : 35.0);
                    }

                    if (IsPaused)
                    {
                        NativeInput.MouseUp(right: false);
                        string pauseKeyName = HotkeyConfig.FormatShortKeyName(PauseHotkey);
                        onStatus?.Invoke($"{prefix}PAUSED (Press {pauseKeyName} to resume)");
                        while (IsPaused && !_haltRequested && !SkipCurrentLayerRequested)
                            await NativeInput.WaitMs(50);
                        if (_haltRequested || SkipCurrentLayerRequested) break;
                        if (isHumanize)
                        {
                            await NativeInput.MoveHumanizedToAsync(x, y, strength, rng);
                            await NativeInput.WaitMs(28.0 + rng!.NextDouble() * 16.0);
                            NativeInput.MouseDown(right: false);
                            await NativeInput.WaitMs(32.0 + rng.NextDouble() * 10.0);
                        }
                        else
                        {
                            NativeInput.MoveTo(x, y);
                            await NativeInput.WaitMs(40);
                            NativeInput.MouseDown(right: false);
                            await NativeInput.WaitMs(35);
                        }
                    }

                    NativeInput.MoveTo(x, y);
                    if (isHumanize)
                    {
                        await NativeInput.WaitTicks(humanStepDelays![pIdx]);
                    }
                    else
                    {
                        await NativeInput.WaitTicks(baseStepTicks);
                    }
                }

                if (isHumanize)
                {
                    if (!_haltRequested && !SkipCurrentLayerRequested)
                    {
                        double endCorner = stroke.Count >= 3 ? ComputeCornerFactor(stroke, stroke.Count - 2) : 0.0;
                        double preUpMs = (endCorner > 0.35 ? 20.0 : 13.0) + rng!.NextDouble() * 9.0;
                        await NativeInput.WaitMs(preUpMs);
                    }
                    NativeInput.MouseUp(right: false);

                    // Airborne wrist follow-through coast after pen lift (button UP -> zero stray ink, natural live cursor inertia)
                    if (settings.HumanizeOvershoot && stroke.Count >= 12 && !_haltRequested && !SkipCurrentLayerRequested)
                    {
                        Vector2 exitVec = stroke[^1] - stroke[Math.Max(0, stroke.Count - 4)];
                        float exitLen = exitVec.Length();
                        if (exitLen > 0.5f)
                        {
                            Vector2 exitDir = exitVec / exitLen;
                            float coastDist = (float)(2.0 + rng!.NextDouble() * (2.5 * strength));
                            Vector2 liftOrigin = NativeInput.MousePos;
                            for (int cStep = 1; cStep <= 2 && !_haltRequested && !SkipCurrentLayerRequested; cStep++)
                            {
                                Vector2 coastPt = liftOrigin + exitDir * (coastDist * (cStep / 2f));
                                NativeInput.MoveTo(Math.Max(0, (int)MathF.Round(coastPt.X)), Math.Max(0, (int)MathF.Round(coastPt.Y)));
                                await NativeInput.WaitMs(4.5 + rng.NextDouble() * 3.5);
                            }
                        }
                    }
                }
                else
                {
                    if (!_haltRequested && !SkipCurrentLayerRequested)
                        await NativeInput.WaitMs(20);
                    NativeInput.MouseUp(right: false);
                }

                onStrokeCompleted?.Invoke(sIdx + 1, strokes.Count);

                if (!_haltRequested && !SkipCurrentLayerRequested)
                {
                    int cooldownMs = ComputeEffectiveStrokeCooldownMs(
                        settings,
                        stroke.Count,
                        sw.Elapsed.TotalMilliseconds,
                        sIdx,
                        rng);

                    if (sIdx + 1 < strokes.Count)
                    {
                        if (cooldownMs > 0)
                            await NativeInput.WaitMs(cooldownMs);
                        else if (isHumanize)
                            await NativeInput.WaitMs(4.0 + rng!.NextDouble() * 6.0);
                    }
                    else if (!manageHotkeys && settings.FreeDrawBypass)
                    {
                        // Keep a safe buffer between the last stroke of this layer and the next color layer
                        int layerTailMs = Math.Min(cooldownMs, 500);
                        if (layerTailMs > 0)
                            await NativeInput.WaitMs(layerTailMs);
                    }
                }

                if (isHumanize && !_haltRequested && !SkipCurrentLayerRequested && sIdx + 1 < strokes.Count)
                {
                    strokesSincePause++;
                    if (strokesSincePause >= nextMicroPauseAt)
                    {
                        // Periodic inspection / reference-glance pause with subtle airborne idle cursor breath
                        double pauseMs = (130.0 + rng!.NextDouble() * (140.0 * strength)) * Math.Clamp(delayScale, 0.5, 1.6);
                        await NativeInput.WaitMs(pauseMs * 0.45);
                        if (settings.HumanizeOvershoot && !_haltRequested && !SkipCurrentLayerRequested)
                        {
                            Vector2 cur = NativeInput.MousePos;
                            int bx = Math.Max(0, (int)MathF.Round(cur.X) + rng.Next(-2, 3));
                            int by = Math.Max(0, (int)MathF.Round(cur.Y) + rng.Next(-2, 3));
                            NativeInput.MoveTo(bx, by);
                        }
                        await NativeInput.WaitMs(pauseMs * 0.55);
                        strokesSincePause = 0;
                        nextMicroPauseAt = rng.Next(18, 31);
                    }
                    else if (settings.HumanizeOvershoot && lastJumpDist > 95f && !settings.FreeDrawBypass)
                    {
                        // Brief cognitive saccade pause on large cross-canvas region jumps in fast/non-bypass mode
                        double glanceMs = (60.0 + rng!.NextDouble() * 85.0) * Math.Clamp(delayScale, 0.5, 1.5);
                        await NativeInput.WaitMs(glanceMs);
                    }
                }
            }

            return !_haltRequested && !SkipCurrentLayerRequested;
        }
        finally
        {
            NativeInput.MouseUp(right: false);
            if (manageHotkeys)
            {
                NativeInput.KeyReleased -= OnGlobalKeyReleased;
                IsRunning = false;
                IsPaused = false;
                SkipCurrentLayerRequested = false;
            }
        }
    }

    private static List<Vector2> BuildImperfectAttemptStroke(IReadOnlyList<Vector2> cleanPoints, double strength, Random rng)
    {
        if (cleanPoints.Count < 2)
            return new List<Vector2>(cleanPoints);

        Vector2 pivot = cleanPoints[0];
        float angleRad = (float)((rng.NextDouble() * 2.0 - 1.0) * (4.0 + 4.5 * strength) * (Math.PI / 180.0));
        if (MathF.Abs(angleRad) < 0.045f)
            angleRad = angleRad >= 0f ? 0.06f : -0.06f;

        float cos = MathF.Cos(angleRad);
        float sin = MathF.Sin(angleRad);
        float shiftX = (float)((rng.Next(2) == 0 ? 1 : -1) * (4.0 + rng.NextDouble() * 4.5));
        float shiftY = (float)((rng.Next(2) == 0 ? 1 : -1) * (3.0 + rng.NextDouble() * 4.5));

        var offset = new List<Vector2>(cleanPoints.Count);
        for (int i = 0; i < cleanPoints.Count; i++)
        {
            Vector2 rel = cleanPoints[i] - pivot;
            Vector2 rot = new(rel.X * cos - rel.Y * sin, rel.X * sin + rel.Y * cos);
            offset.Add(pivot + rot + new Vector2(shiftX, shiftY));
        }

        return offset;
    }

    private static async Task<double> ExecuteHumanStrokePointsAsync(
        IReadOnlyList<Vector2> stroke,
        Vector2 origin,
        DrawSettings settings,
        long tierBaseStepTicks,
        double strength,
        double delayScale,
        bool allowOvershoot,
        Random rng,
        string prefix,
        int strokeIndex,
        int totalStrokes,
        Action<string>? onStatus,
        Action<double, int, int>? onPointProgress,
        bool fastIntraZoneHop = false)
    {
        if (stroke.Count == 0)
            return 0.0;

        long[] stepDelays = BuildHumanStrokeStepDelays(stroke, tierBaseStepTicks, strength, delayScale, rng);
        var sw = Stopwatch.StartNew();
        bool isDown = false;
        int bypassSplitAt = rng.Next(7200, 8001);

        for (int pIdx = 0; pIdx < stroke.Count; pIdx++)
        {
            if (_haltRequested || SkipCurrentLayerRequested) break;

            int x = (int)MathF.Round(origin.X + stroke[pIdx].X);
            int y = (int)MathF.Round(origin.Y + stroke[pIdx].Y);

            if (pIdx == 0 || pIdx == stroke.Count - 1 || pIdx % 25 == 0)
            {
                onStatus?.Invoke($"{prefix}Stroke {strokeIndex + 1}/{totalStrokes}\nPoint {pIdx + 1}/{stroke.Count}");
                onPointProgress?.Invoke((pIdx + 1) / (double)stroke.Count, pIdx + 1, stroke.Count);
            }

            if (!isDown)
            {
                isDown = true;
                Vector2 curPos = NativeInput.MousePos;
                Vector2 targetPos = new(x, y);
                float dist = Vector2.Distance(curPos, targetPos);

                bool isFastWristHop = fastIntraZoneHop && dist <= 16f;
                if (isFastWristHop)
                {
                    // Crisp fast intra-zone wrist hop (subSteps = 1, 4-8 ms aim settle)
                    int hopSteps = dist < 3f ? 1 : Math.Clamp((int)MathF.Round(dist * 0.30f), 2, 4);
                    for (int h = 1; h <= hopSteps && !_haltRequested && !SkipCurrentLayerRequested; h++)
                    {
                        var pt = Vector2.Lerp(curPos, targetPos, h / (float)hopSteps);
                        NativeInput.MoveTo((int)MathF.Round(pt.X), (int)MathF.Round(pt.Y));
                        long hopTick = (long)Math.Round(10_500.0 * (0.85 + rng.NextDouble() * 0.30));
                        await NativeInput.WaitTicks(hopTick);
                    }
                }
                else
                {
                    var arc = BuildHumanizedArc(curPos, targetPos, strength, rng, allowOvershoot: allowOvershoot);
                    int subSteps = dist < 25f ? 1 : (dist < 100f ? 2 : 3);
                    int totalMicro = Math.Max(1, (arc.Count - 1) * subSteps);
                    int microIdx = 0;

                    for (int i = 1; i < arc.Count && !_haltRequested && !SkipCurrentLayerRequested; i++)
                    {
                        Vector2 segStart = arc[i - 1];
                        Vector2 segEnd = arc[i];
                        for (int sub = 1; sub <= subSteps; sub++)
                        {
                            if (_haltRequested || SkipCurrentLayerRequested) break;
                            var pt = sub == subSteps
                                ? segEnd
                                : Vector2.Lerp(segStart, segEnd, sub / (float)subSteps);
                            NativeInput.MoveTo((int)MathF.Round(pt.X), (int)MathF.Round(pt.Y));
                            double u = totalMicro > 1 ? microIdx / (double)(totalMicro - 1) : 0.5;
                            double homingSlow = u > 0.65 ? (u - 0.65) * 2.8 : (u < 0.25 ? (0.25 - u) * 1.6 : 0.0);
                            long arcTick = (long)Math.Round((15_500.0 + 11_000.0 * homingSlow) * (0.88 + rng.NextDouble() * 0.24));
                            await NativeInput.WaitTicks(arcTick);
                            microIdx++;
                        }
                    }
                }

                if (_haltRequested || SkipCurrentLayerRequested) break;

                double aimSettleMs = isFastWristHop
                    ? (4.0 + rng.NextDouble() * 4.0)
                    : (dist < 20f
                        ? (6.0 + rng.NextDouble() * 7.0)
                        : (dist < 100f ? (12.0 + rng.NextDouble() * 12.0) : (22.0 + rng.NextDouble() * 22.0)));
                NativeInput.MoveTo(x, y);
                await NativeInput.WaitMs(aimSettleMs);
                NativeInput.MouseDown(right: false);
                await NativeInput.WaitMs(30.0 + rng.NextDouble() * 12.0);

                // Tangential 1-px press-in along initial stroke direction
                int nudgeDx = 0, nudgeDy = 0;
                if (stroke.Count >= 2)
                {
                    Vector2 initDir = stroke[Math.Min(2, stroke.Count - 1)] - stroke[0];
                    float iLen = initDir.Length();
                    if (iLen > 0.25f)
                    {
                        nudgeDx = (int)MathF.Round(initDir.X / iLen);
                        nudgeDy = (int)MathF.Round(initDir.Y / iLen);
                    }
                }
                if (nudgeDx == 0 && nudgeDy == 0)
                {
                    nudgeDx = rng.Next(2) == 0 ? 1 : -1;
                    nudgeDy = rng.Next(-1, 2);
                }
                NativeInput.MoveTo(Math.Max(0, x + nudgeDx), Math.Max(0, y + nudgeDy));
                await NativeInput.WaitMs(5.0 + rng.NextDouble() * 4.0);
                NativeInput.MoveTo(x, y);
                await NativeInput.WaitMs(4.0 + rng.NextDouble() * 4.0);
            }
            else if (settings.FreeDrawBypass && pIdx % bypassSplitAt == 0)
            {
                NativeInput.MouseUp(right: false);
                await NativeInput.WaitMs(18.0 + rng.NextDouble() * 6.0);
                NativeInput.MouseDown(right: false);
                await NativeInput.WaitMs(32.0 + rng.NextDouble() * 10.0);
            }

            if (IsPaused)
            {
                NativeInput.MouseUp(right: false);
                string pauseKeyName = HotkeyConfig.FormatShortKeyName(PauseHotkey);
                onStatus?.Invoke($"{prefix}PAUSED (Press {pauseKeyName} to resume)");
                while (IsPaused && !_haltRequested && !SkipCurrentLayerRequested)
                    await NativeInput.WaitMs(50);
                if (_haltRequested || SkipCurrentLayerRequested) break;
                await NativeInput.MoveHumanizedToAsync(x, y, strength, rng, allowOvershoot: allowOvershoot);
                await NativeInput.WaitMs(28.0 + rng.NextDouble() * 16.0);
                NativeInput.MouseDown(right: false);
                await NativeInput.WaitMs(32.0 + rng.NextDouble() * 10.0);
            }

            NativeInput.MoveTo(x, y);
            await NativeInput.WaitTicks(stepDelays[pIdx]);
        }

        if (!_haltRequested && !SkipCurrentLayerRequested)
        {
            double endCorner = stroke.Count >= 3 ? ComputeCornerFactor(stroke, stroke.Count - 2) : 0.0;
            double preUpMs = (endCorner > 0.35 ? 20.0 : 13.0) + rng.NextDouble() * 9.0;
            await NativeInput.WaitMs(preUpMs);
        }
        NativeInput.MouseUp(right: false);

        // Airborne wrist follow-through coast after pen lift
        if (allowOvershoot && stroke.Count >= 10 && !_haltRequested && !SkipCurrentLayerRequested)
        {
            Vector2 exitVec = stroke[^1] - stroke[Math.Max(0, stroke.Count - 4)];
            float exitLen = exitVec.Length();
            if (exitLen > 0.5f)
            {
                Vector2 exitDir = exitVec / exitLen;
                float coastDist = (float)(2.0 + rng.NextDouble() * (2.5 * strength));
                Vector2 liftOrigin = NativeInput.MousePos;
                for (int cStep = 1; cStep <= 2 && !_haltRequested && !SkipCurrentLayerRequested; cStep++)
                {
                    Vector2 coastPt = liftOrigin + exitDir * (coastDist * (cStep / 2f));
                    NativeInput.MoveTo(Math.Max(0, (int)MathF.Round(coastPt.X)), Math.Max(0, (int)MathF.Round(coastPt.Y)));
                    await NativeInput.WaitMs(4.5 + rng.NextDouble() * 3.5);
                }
            }
        }

        return sw.Elapsed.TotalMilliseconds;
    }

    public static async Task<bool> DrawHumanStrokesAsync(
        IReadOnlyList<HumanStroke> plan,
        Vector2 origin,
        DrawSettings settings,
        string? layerHeader = null,
        Action<string>? onStatus = null,
        bool manageHotkeys = true,
        Action<DrawProgress>? onProgress = null,
        Action<int, int>? onStrokeCompleted = null,
        int canvasWidth = 0,
        int canvasHeight = 0,
        BrushToolState? brushState = null)
    {
        if (plan is null || plan.Count == 0)
            return true;

        settings ??= new DrawSettings();

        if (manageHotkeys)
        {
            if (IsRunning) return false;
            IsRunning = true;
            IsPaused = false;
            _haltRequested = false;
            SkipCurrentLayerRequested = false;
            NativeInput.KeyReleased += OnGlobalKeyReleased;
        }

        try
        {
            string prefix = string.IsNullOrEmpty(layerHeader) ? "" : $"{layerHeader}\n";
            string headline = string.IsNullOrEmpty(layerHeader) ? "Artist Drawing" : layerHeader;

            if (manageHotkeys)
            {
                await NativeInput.WaitMs(160);
                var firstPt = plan.FirstOrDefault(s => s?.Points is not null && s.Points.Count > 0)?.Points[0] ?? Vector2.Zero;
                int focusX = canvasWidth > 0 ? (int)origin.X + canvasWidth / 2 : (int)(origin.X + firstPt.X);
                int focusY = canvasHeight > 0 ? (int)origin.Y + canvasHeight / 2 : (int)(origin.Y + firstPt.Y);
                NativeInput.FocusWindowAt(focusX, focusY);
                await NativeInput.WaitMs(40);
            }

            IReadOnlyList<HumanStroke> strokes = settings.FreeDrawBypass
                ? EnforceFreeDrawMaxHumanStrokeLength(plan, maxPointsPerStroke: 250)
                : plan;

            if (strokes.Count == 0)
                return true;

            double strength = Math.Clamp(settings.HumanizeStrength, 0.1, 1.0);
            double delayScale = Math.Clamp(settings.HumanizeDelayScale, 0.5, 2.0);
            long baseStepTicks = Math.Max(1000L, settings.IntervalTicks);
            int undoPct = Math.Clamp(settings.HumanizeUndoRealismPct, 0, 10);
            var rng = new Random();

            var runSw = Stopwatch.StartNew();
            double baselineSecPerStroke = EstimateDrawDuration(strokes, settings, layerCount: 1).TotalSeconds / strokes.Count;

            int gestureStrokesDrawn = 0;
            bool gesturePhaseHandled = false;
            StrokeTier? prevTier = null;
            int? prevClusterId = null;
            var activeBrushState = brushState ?? new BrushToolState();
            BrushToolHelper.AssignBrushTargets(strokes, settings);
            CoalesceZoneBrushTargets(strokes, settings);

            for (int sIdx = 0; sIdx < strokes.Count; sIdx++)
            {
                if (_haltRequested || SkipCurrentLayerRequested) break;

                var hs = strokes[sIdx];
                if (hs?.Points is null || hs.Points.Count == 0) continue;

                // Handle transition out of optional Gesture opener pass
                if (prevTier == StrokeTier.Gesture && hs.Tier != StrokeTier.Gesture && gestureStrokesDrawn > 0 && !gesturePhaseHandled)
                {
                    gesturePhaseHandled = true;
                    // When AutoTransparency is enabled, keep the faint 75% underdrawing unless Undo Realism % explicitly requests temporary undo
                    bool shouldUndoGesture = settings.HumanizeCanvasType == HumanizeCanvasType.SingleLayer && undoPct > 0;
                    if (shouldUndoGesture)
                    {
                        await NativeInput.WaitMs(220.0 + rng.NextDouble() * 140.0);
                        for (int u = 0; u < gestureStrokesDrawn && !_haltRequested && !SkipCurrentLayerRequested; u++)
                        {
                            await NativeInput.SendCtrlZAsync();
                            await NativeInput.WaitMs(80.0 + rng.NextDouble() * 60.0);
                        }
                        if (settings.FreeDrawBypass && !_haltRequested && !SkipCurrentLayerRequested)
                            await NativeInput.WaitMs(300.0);
                    }
                    else if (settings.HumanizeCanvasType == HumanizeCanvasType.MultiLayer && settings.PauseBetweenLayers)
                    {
                        IsPaused = true;
                        string pauseKeyName = HotkeyConfig.FormatShortKeyName(PauseHotkey);
                        onStatus?.Invoke($"{prefix}Gesture pass done — switch to Lineart layer, press {pauseKeyName}");
                        while (IsPaused && !_haltRequested && !SkipCurrentLayerRequested)
                            await NativeInput.WaitMs(50);
                    }

                    if (_haltRequested || SkipCurrentLayerRequested) break;
                }

                // State-cached Auto Brush Thickness & Transparency switching (only fires when tier/target changes)
                var (defSize, defTransp) = BrushToolHelper.ResolveTierBrushTargets(hs.Tier, settings);
                await BrushToolHelper.ExecuteBrushSwitchAsync(
                    hs.TargetBrushSize ?? defSize,
                    hs.TargetTransparencyPct ?? defTransp,
                    settings,
                    activeBrushState,
                    isHumanize: true,
                    strength,
                    rng,
                    shouldStop: () => _haltRequested || SkipCurrentLayerRequested,
                    isPaused: () => IsPaused,
                    onStatus: onStatus,
                    statusPrefix: prefix);

                if (_haltRequested || SkipCurrentLayerRequested) break;

                double speedMul = Math.Clamp(hs.SpeedMultiplier > 0 ? hs.SpeedMultiplier : 1.0, 0.4, 2.5);
                long tierStepTicks = Math.Max(1000L, (long)Math.Round(baseStepTicks / speedMul));
                bool allowOvershoot = settings.HumanizeOvershoot && hs.AllowOvershoot;

                // Optional Undo Realism (0-10% on Tier 1 MacroStructure strokes): draw slightly offset, pause, Ctrl+Z, redraw cleanly
                if (undoPct > 0 && hs.Tier == StrokeTier.MacroStructure && hs.Points.Count >= 6 && rng.Next(100) < undoPct)
                {
                    var missStroke = BuildImperfectAttemptStroke(hs.Points, strength, rng);
                    await ExecuteHumanStrokePointsAsync(
                        missStroke,
                        origin,
                        settings,
                        tierStepTicks,
                        strength,
                        delayScale,
                        allowOvershoot,
                        rng,
                        prefix,
                        sIdx,
                        strokes.Count,
                        onStatus,
                        onPointProgress: null);

                    if (!_haltRequested && !SkipCurrentLayerRequested)
                    {
                        await NativeInput.WaitMs(250.0 + rng.NextDouble() * 150.0);
                        await NativeInput.SendCtrlZAsync();
                        await NativeInput.WaitMs(settings.FreeDrawBypass ? (420.0 + rng.NextDouble() * 120.0) : (100.0 + rng.NextDouble() * 60.0));
                    }

                    if (_haltRequested || SkipCurrentLayerRequested) break;
                }

                int capturedIdx = sIdx;
                bool sameZoneHop = prevClusterId.HasValue && prevClusterId.Value == hs.RegionClusterId;
                double elapsedMs = await ExecuteHumanStrokePointsAsync(
                    hs.Points,
                    origin,
                    settings,
                    tierStepTicks,
                    strength,
                    delayScale,
                    allowOvershoot,
                    rng,
                    prefix,
                    sIdx,
                    strokes.Count,
                    onStatus,
                    onPointProgress: onProgress is null ? null : (frac, ptNum, ptTotal) =>
                    {
                        double pct = Math.Clamp((capturedIdx + frac) * 100.0 / strokes.Count, 0.0, 100.0);
                        double secPerStroke = capturedIdx >= 3
                            ? (runSw.Elapsed.TotalSeconds / capturedIdx) * 0.7 + baselineSecPerStroke * 0.3
                            : baselineSecPerStroke;
                        double remSec = Math.Max(0.0, (strokes.Count - capturedIdx) * secPerStroke);
                        onProgress.Invoke(new DrawProgress
                        {
                            Percent = pct,
                            Headline = headline,
                            Detail = $"{hs.Tier} · Stroke {capturedIdx + 1}/{strokes.Count} · Pt {ptNum}/{ptTotal}",
                            RemainingEta = FormatDuration(TimeSpan.FromSeconds(remSec))
                        });
                    },
                    fastIntraZoneHop: sameZoneHop);

                if (hs.Tier == StrokeTier.Gesture)
                    gestureStrokesDrawn++;

                prevTier = hs.Tier;
                prevClusterId = hs.RegionClusterId;
                onStrokeCompleted?.Invoke(sIdx + 1, strokes.Count);

                if (!_haltRequested && !SkipCurrentLayerRequested)
                {
                    int cooldownMs = ComputeEffectiveStrokeCooldownMs(
                        settings,
                        hs.Points.Count,
                        elapsedMs,
                        sIdx,
                        rng);

                    if (sIdx + 1 < strokes.Count)
                    {
                        var nextHs = strokes[sIdx + 1];
                        bool zoneChanged = nextHs.RegionClusterId != hs.RegionClusterId;
                        double rhythmGapMs = zoneChanged
                            ? (180.0 + rng.NextDouble() * 200.0) * delayScale
                            : (20.0 + rng.NextDouble() * 35.0) * delayScale;

                        double waitMs = Math.Max(cooldownMs, rhythmGapMs);
                        if (waitMs > 0.0)
                            await NativeInput.WaitMs(waitMs);
                    }
                    else if (!manageHotkeys && settings.FreeDrawBypass)
                    {
                        int layerTailMs = Math.Min(cooldownMs, 500);
                        if (layerTailMs > 0)
                            await NativeInput.WaitMs(layerTailMs);
                    }
                }
            }

            if (manageHotkeys && !_haltRequested && !SkipCurrentLayerRequested && activeBrushState.TotalSwitchCount > 0)
            {
                await BrushToolHelper.ExecuteBrushSwitchAsync(
                    settings.TierSizeSecondary,
                    0,
                    settings,
                    activeBrushState,
                    isHumanize: true,
                    strength,
                    rng,
                    shouldStop: () => _haltRequested || SkipCurrentLayerRequested,
                    isPaused: () => IsPaused,
                    onStatus: onStatus,
                    statusPrefix: prefix);
            }

            return !_haltRequested && !SkipCurrentLayerRequested;
        }
        finally
        {
            NativeInput.MouseUp(right: false);
            if (manageHotkeys)
            {
                NativeInput.KeyReleased -= OnGlobalKeyReleased;
                IsRunning = false;
                IsPaused = false;
                SkipCurrentLayerRequested = false;
            }
        }
    }

    private static SKBitmap BuildCompositeBitmapFromLayers(IReadOnlyList<ColorLayer> layers)
    {
        int w = Math.Max(1, layers[0].MaskBitmap.Width);
        int h = Math.Max(1, layers[0].MaskBitmap.Height);
        var composite = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(composite);
        canvas.Clear(SKColors.White);
        for (int i = 0; i < layers.Count; i++)
        {
            if (layers[i]?.MaskBitmap is not null && layers[i].IsEnabled)
                canvas.DrawBitmap(layers[i].MaskBitmap, 0, 0);
        }
        return composite;
    }

    private static async Task SwitchToColorLayerAsync(
        ColorLayer layer,
        bool isFirstClick,
        AutoColorMode mode,
        List<MacroAction> macroActions,
        int switchDelay,
        bool isHumanize,
        double strength,
        Random? rng)
    {
        if (mode == AutoColorMode.PaletteSwatches && layer.SwatchPosition.HasValue)
        {
            var pos = layer.SwatchPosition.Value;
            await NativeInput.ReliableClickAt(
                (int)pos.X, (int)pos.Y, right: false, holdMs: 45,
                humanize: isHumanize, humanizeStrength: strength, rng: rng);
            if (isFirstClick)
            {
                await NativeInput.WaitMs(isHumanize ? (50.0 + rng!.NextDouble() * 30.0) : 60.0);
                await NativeInput.ReliableClickAt(
                    (int)pos.X, (int)pos.Y, right: false, holdMs: 45,
                    humanize: isHumanize, humanizeStrength: strength, rng: rng);
            }
            double actualSwitch = isHumanize
                ? Math.Max(50.0, switchDelay * (0.90 + rng!.NextDouble() * 0.28))
                : switchDelay;
            await NativeInput.WaitMs(actualSwitch);
        }
        else if (mode == AutoColorMode.QuantizeHex && macroActions.Count > 0)
        {
            foreach (var step in macroActions.Select(a => a.CloneWithColor(layer.Color)))
            {
                if (_haltRequested || SkipCurrentLayerRequested) break;
                await step.ExecuteAsync(humanize: isHumanize, humanizeStrength: strength, rng: rng);
                double stepDelay = Math.Max(15, step.DelayMs);
                if (isHumanize)
                    stepDelay = Math.Max(15.0, stepDelay * (0.85 + rng!.NextDouble() * 0.40));
                await NativeInput.WaitMs(stepDelay);
            }

            if (!_haltRequested && !SkipCurrentLayerRequested)
            {
                double actualSwitch = isHumanize
                    ? Math.Max(50.0, switchDelay * (0.90 + rng!.NextDouble() * 0.28))
                    : switchDelay;
                await NativeInput.WaitMs(actualSwitch);
            }
        }
    }

    public static async Task<(bool Completed, int LayersDrawn)> DrawColorLayersAsync(
        List<ColorLayer> layers,
        AutoColorMode mode,
        List<MacroAction> macroActions,
        Vector2 origin,
        DrawSettings settings,
        Action<string>? onStatus = null,
        Action<DrawProgress>? onProgress = null,
        Action<ColorLayer>? onLayerCompleted = null,
        SKBitmap? sourceBitmap = null)
    {
        var activeLayers = layers.Where(l => l.IsEnabled && l.PixelCount > 0).ToList();
        if (activeLayers.Count == 0 || IsRunning) return (false, 0);

        IsRunning = true;
        IsPaused = false;
        _haltRequested = false;
        SkipCurrentLayerRequested = false;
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
            bool isHumanize = settings.Mode == DrawMode.Humanize;
            double strength = Math.Clamp(settings.HumanizeStrength, 0.1, 1.0);
            Random? rng = isHumanize ? new Random() : null;
            var sharedBrushState = new BrushToolState();

            // v2.3 Artist-Grade Speedpaint Color workflow (Bot mode below stays 100% untouched!)
            if (isHumanize && settings.HumanizeStyle == HumanizeStyle.SpeedpaintColor)
            {
                using SKBitmap? tempComposite = sourceBitmap is null ? BuildCompositeBitmapFromLayers(activeLayers) : null;
                SKBitmap planSource = sourceBitmap ?? tempComposite!;

                onStatus?.Invoke("Planning speedpaint layers & CSI lineart...");
                var (lineart, layerFills) = BuildHumanizedColorSpeedpaintPlan(planSource, activeLayers, settings, rng);

                int inkIdx = lineart.FirstOrDefault()?.TargetLayerIndex ?? FindDarkestActiveLayerIndex(activeLayers);
                if (inkIdx < 0 || inkIdx >= activeLayers.Count)
                    inkIdx = activeLayers.Count - 1;

                var orderedFillIndices = layerFills.Keys
                    .Where(idx => idx >= 0 && idx < activeLayers.Count)
                    .OrderByDescending(idx =>
                    {
                        var c = activeLayers[idx].Color;
                        return 0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue;
                    })
                    .ThenByDescending(idx => activeLayers[idx].PixelCount)
                    .ToList();

                var allPlanned = OrderSpeedpaintPlanStrokes(lineart, layerFills, activeLayers, settings.HumanizeCanvasType);
                int totalPlanStrokes = Math.Max(1, allPlanned.Count);
                double planBaselineTotalSec = EstimateDrawDuration(allPlanned, settings, layerCount: activeLayers.Count).TotalSeconds;
                double planBaselineSecPerStroke = Math.Max(0.15, planBaselineTotalSec / totalPlanStrokes);
                int planStrokesDone = 0;
                var speedSw = Stopwatch.StartNew();
                bool firstColorSwitch = true;
                int? currentColorIdx = null;

                async Task<bool> RunSpeedpaintPassAsync(
                    string passHeader,
                    ColorLayer passLayer,
                    int passColorIdx,
                    IReadOnlyList<HumanStroke> passStrokes,
                    bool isLayerFillPass)
                {
                    if (_haltRequested || passStrokes.Count == 0)
                        return !_haltRequested;

                    SkipCurrentLayerRequested = false;

                    if (currentColorIdx != passColorIdx)
                    {
                        onStatus?.Invoke($"{passHeader}\nSwitching color...");
                        onProgress?.Invoke(new DrawProgress
                        {
                            Percent = Math.Clamp(planStrokesDone * 100.0 / totalPlanStrokes, 0.0, 99.9),
                            Headline = passHeader,
                            Detail = "Switching color...",
                            RemainingEta = FormatDuration(TimeSpan.FromSeconds(Math.Max(0.0, (totalPlanStrokes - planStrokesDone) * planBaselineSecPerStroke)))
                        });

                        await SwitchToColorLayerAsync(passLayer, firstColorSwitch, mode, macroActions, switchDelay, true, strength, rng);
                        firstColorSwitch = false;
                        currentColorIdx = passColorIdx;
                    }

                    if (_haltRequested) return false;
                    if (SkipCurrentLayerRequested)
                    {
                        planStrokesDone = Math.Min(totalPlanStrokes, planStrokesDone + passStrokes.Count);
                        if (isLayerFillPass) onLayerCompleted?.Invoke(passLayer);
                        return false;
                    }

                    if (settings.PauseBetweenLayers)
                    {
                        IsPaused = true;
                        string pauseKeyName = HotkeyConfig.FormatShortKeyName(PauseHotkey);
                        onStatus?.Invoke($"{passHeader}\nPick {passLayer.DisplayHex}, then press {pauseKeyName} to draw");
                        while (IsPaused && !_haltRequested && !SkipCurrentLayerRequested)
                            await NativeInput.WaitMs(50);
                    }

                    if (_haltRequested) return false;
                    if (SkipCurrentLayerRequested)
                    {
                        planStrokesDone = Math.Min(totalPlanStrokes, planStrokesDone + passStrokes.Count);
                        if (isLayerFillPass) onLayerCompleted?.Invoke(passLayer);
                        return false;
                    }

                    int baseDone = planStrokesDone;
                    bool ok = await DrawHumanStrokesAsync(
                        passStrokes,
                        origin,
                        settings,
                        layerHeader: passHeader,
                        onStatus: onStatus,
                        manageHotkeys: false,
                        onProgress: null,
                        onStrokeCompleted: (doneInPass, totalInPass) =>
                        {
                            planStrokesDone = Math.Min(totalPlanStrokes, baseDone + doneInPass);
                            int rem = Math.Max(0, totalPlanStrokes - planStrokesDone);
                            double secPer = planStrokesDone >= 3
                                ? (speedSw.Elapsed.TotalSeconds / planStrokesDone) * 0.7 + planBaselineSecPerStroke * 0.3
                                : planBaselineSecPerStroke;
                            onProgress?.Invoke(new DrawProgress
                            {
                                Percent = Math.Clamp(planStrokesDone * 100.0 / totalPlanStrokes, 0.0, 100.0),
                                Headline = passHeader,
                                Detail = $"Stroke {doneInPass}/{totalInPass}",
                                RemainingEta = FormatDuration(TimeSpan.FromSeconds(rem * secPer))
                            });
                        },
                        canvasWidth: planSource.Width,
                        canvasHeight: planSource.Height,
                        brushState: sharedBrushState);

                    planStrokesDone = Math.Max(planStrokesDone, Math.Min(totalPlanStrokes, baseDone + passStrokes.Count));
                    if (isLayerFillPass)
                        onLayerCompleted?.Invoke(passLayer);
                    return ok;
                }

                if (settings.HumanizeCanvasType == HumanizeCanvasType.MultiLayer)
                {
                    // MultiLayer: Global CSI Lineart FIRST, optional pause to add layer below, then marker fill layers
                    if (lineart.Count > 0 && !_haltRequested)
                    {
                        var inkLayer = activeLayers[inkIdx];
                        await RunSpeedpaintPassAsync($"Lineart Pass ({inkLayer.DisplayHex})", inkLayer, inkIdx, lineart, isLayerFillPass: false);

                        if (!_haltRequested && settings.PauseBetweenLayers && orderedFillIndices.Count > 0)
                        {
                            IsPaused = true;
                            string pauseKeyName = HotkeyConfig.FormatShortKeyName(PauseHotkey);
                            onStatus?.Invoke($"Lineart done!\nAdd a color layer below, then press {pauseKeyName} to paint fills");
                            while (IsPaused && !_haltRequested)
                                await NativeInput.WaitMs(50);
                        }
                    }

                    for (int fi = 0; fi < orderedFillIndices.Count && !_haltRequested; fi++)
                    {
                        int idx = orderedFillIndices[fi];
                        var layer = activeLayers[idx];
                        string header = $"Fill {fi + 1}/{orderedFillIndices.Count} ({layer.DisplayHex})";
                        bool ok = await RunSpeedpaintPassAsync(header, layer, idx, layerFills[idx], isLayerFillPass: true);
                        if (ok) drawnCount++;
                    }
                }
                else
                {
                    // SingleLayer: Flat/shadow marker fill layers FIRST (lightest -> darker), crisp CSI lineart LAST on top
                    for (int fi = 0; fi < orderedFillIndices.Count && !_haltRequested; fi++)
                    {
                        int idx = orderedFillIndices[fi];
                        var layer = activeLayers[idx];
                        string header = $"Layer {fi + 1}/{orderedFillIndices.Count} ({layer.DisplayHex})";
                        bool ok = await RunSpeedpaintPassAsync(header, layer, idx, layerFills[idx], isLayerFillPass: true);
                        if (ok) drawnCount++;
                    }

                    if (lineart.Count > 0 && !_haltRequested)
                    {
                        var inkLayer = activeLayers[inkIdx];
                        await RunSpeedpaintPassAsync($"Lineart Finish ({inkLayer.DisplayHex})", inkLayer, inkIdx, lineart, isLayerFillPass: false);
                    }
                }

                if (!_haltRequested && sharedBrushState.TotalSwitchCount > 0)
                {
                    await BrushToolHelper.ExecuteBrushSwitchAsync(
                        settings.TierSizeSecondary,
                        0,
                        settings,
                        sharedBrushState,
                        isHumanize: true,
                        strength,
                        rng,
                        shouldStop: () => _haltRequested,
                        isPaused: () => IsPaused,
                        onStatus: onStatus);
                }

                return (!_haltRequested, drawnCount);
            }

            int totalEstimatedStrokes = Math.Max(1, activeLayers.Sum(l => Math.Max(1, l.StrokeCount)));
            double baselineTotalSec = activeLayers.Sum(l => l.EstimatedDuration > TimeSpan.Zero ? l.EstimatedDuration.TotalSeconds : Math.Max(1, l.StrokeCount) * 1.05);
            double baselineSecPerStroke = Math.Max(0.15, baselineTotalSec / totalEstimatedStrokes);
            int globalStrokesCompleted = 0;
            var runSw = Stopwatch.StartNew();

            for (int i = 0; i < activeLayers.Count; i++)
            {
                if (_haltRequested) break;
                SkipCurrentLayerRequested = false;

                var layer = activeLayers[i];
                string header = $"Layer {i + 1}/{activeLayers.Count} ({layer.DisplayHex})";
                onStatus?.Invoke($"{header}\nSwitching color...");
                onProgress?.Invoke(new DrawProgress
                {
                    Percent = Math.Clamp(globalStrokesCompleted * 100.0 / totalEstimatedStrokes, 0.0, 99.9),
                    Headline = header,
                    Detail = "Switching color...",
                    RemainingEta = FormatDuration(TimeSpan.FromSeconds(Math.Max(0.0, (totalEstimatedStrokes - globalStrokesCompleted) * baselineSecPerStroke)))
                });

                if (mode == AutoColorMode.PaletteSwatches && layer.SwatchPosition.HasValue)
                {
                    var pos = layer.SwatchPosition.Value;
                    await NativeInput.ReliableClickAt(
                        (int)pos.X, (int)pos.Y, right: false, holdMs: 45,
                        humanize: isHumanize, humanizeStrength: strength, rng: rng);
                    if (i == 0)
                    {
                        await NativeInput.WaitMs(isHumanize ? (50.0 + rng!.NextDouble() * 30.0) : 60.0);
                        await NativeInput.ReliableClickAt(
                            (int)pos.X, (int)pos.Y, right: false, holdMs: 45,
                            humanize: isHumanize, humanizeStrength: strength, rng: rng);
                    }
                    double actualSwitch = isHumanize
                        ? Math.Max(50.0, switchDelay * (0.90 + rng!.NextDouble() * 0.28))
                        : switchDelay;
                    await NativeInput.WaitMs(actualSwitch);
                }
                else if (mode == AutoColorMode.QuantizeHex && macroActions.Count > 0)
                {
                    foreach (var step in macroActions.Select(a => a.CloneWithColor(layer.Color)))
                    {
                        if (_haltRequested || SkipCurrentLayerRequested) break;
                        await step.ExecuteAsync(humanize: isHumanize, humanizeStrength: strength, rng: rng);
                        double stepDelay = Math.Max(15, step.DelayMs);
                        if (isHumanize)
                            stepDelay = Math.Max(15.0, stepDelay * (0.85 + rng!.NextDouble() * 0.40));
                        await NativeInput.WaitMs(stepDelay);
                    }

                    if (!_haltRequested && !SkipCurrentLayerRequested)
                    {
                        double actualSwitch = isHumanize
                            ? Math.Max(50.0, switchDelay * (0.90 + rng!.NextDouble() * 0.28))
                            : switchDelay;
                        await NativeInput.WaitMs(actualSwitch);
                    }
                }

                if (_haltRequested) break;
                if (SkipCurrentLayerRequested)
                {
                    globalStrokesCompleted = Math.Min(totalEstimatedStrokes, globalStrokesCompleted + Math.Max(1, layer.StrokeCount));
                    onLayerCompleted?.Invoke(layer);
                    continue;
                }

                if (settings.PauseBetweenLayers)
                {
                    IsPaused = true;
                    string pauseKeyName = HotkeyConfig.FormatShortKeyName(PauseHotkey);
                    onStatus?.Invoke($"{header}\nPick {layer.DisplayHex}, then press {pauseKeyName} to draw");
                    while (IsPaused && !_haltRequested && !SkipCurrentLayerRequested)
                        await NativeInput.WaitMs(50);
                }

                if (_haltRequested) break;
                if (SkipCurrentLayerRequested)
                {
                    globalStrokesCompleted = Math.Min(totalEstimatedStrokes, globalStrokesCompleted + Math.Max(1, layer.StrokeCount));
                    onLayerCompleted?.Invoke(layer);
                    continue;
                }

                int layerStrokesBefore = globalStrokesCompleted;
                int layerEstimated = Math.Max(1, layer.StrokeCount);
                bool layerCompleted = await DrawSingleAsync(
                    layer.MaskBitmap,
                    isColorMask: true,
                    origin,
                    settings,
                    layerHeader: header,
                    onStatus: onStatus,
                    manageHotkeys: false,
                    onProgress: null,
                    onStrokeCompleted: (doneInLayer, totalInLayer) =>
                    {
                        globalStrokesCompleted = Math.Min(totalEstimatedStrokes, layerStrokesBefore + doneInLayer);
                        int remStrokes = Math.Max(0, totalEstimatedStrokes - globalStrokesCompleted);
                        double secPerStroke = globalStrokesCompleted >= 3
                            ? (runSw.Elapsed.TotalSeconds / globalStrokesCompleted) * 0.7 + baselineSecPerStroke * 0.3
                            : baselineSecPerStroke;
                        onProgress?.Invoke(new DrawProgress
                        {
                            Percent = Math.Clamp(globalStrokesCompleted * 100.0 / totalEstimatedStrokes, 0.0, 100.0),
                            Headline = header,
                            Detail = $"Stroke {doneInLayer}/{totalInLayer}",
                            RemainingEta = FormatDuration(TimeSpan.FromSeconds(remStrokes * secPerStroke))
                        });
                    },
                    brushState: sharedBrushState);

                if (_haltRequested) break;

                // Ensure global stroke counter advances cleanly if layer finished or was skipped
                globalStrokesCompleted = Math.Max(globalStrokesCompleted, Math.Min(totalEstimatedStrokes, layerStrokesBefore + layerEstimated));
                onLayerCompleted?.Invoke(layer);
                if (layerCompleted)
                    drawnCount++;
            }

            if (isHumanize && settings.HumanizeStyle == HumanizeStyle.ShadedSketch && !_haltRequested)
            {
                using SKBitmap? tempComposite = sourceBitmap is null ? BuildCompositeBitmapFromLayers(activeLayers) : null;
                SKBitmap hatchSrc = sourceBitmap ?? tempComposite!;
                var hatches = ArtisticFillEngine.GenerateCrossHatchStrokes(
                    hatchSrc,
                    hatchDensity: Math.Clamp(settings.HumanizeHatchDensity, 1, 5),
                    humanizeStrength: strength,
                    minStrokePoints: Math.Max(3, Math.Clamp(settings.HumanizeMinContourLength, 1, 50)),
                    rng: rng);

                if (hatches.Count > 0)
                {
                    int inkIdx = FindDarkestActiveLayerIndex(activeLayers);
                    if (inkIdx >= 0)
                    {
                        var inkLayer = activeLayers[inkIdx];
                        await SwitchToColorLayerAsync(inkLayer, isFirstClick: false, mode, macroActions, switchDelay, true, strength, rng);
                        if (!_haltRequested)
                        {
                            await DrawHumanStrokesAsync(
                                hatches,
                                origin,
                                settings,
                                layerHeader: $"Shading Hatch ({inkLayer.DisplayHex})",
                                onStatus: onStatus,
                                manageHotkeys: false,
                                onProgress: null,
                                onStrokeCompleted: null,
                                canvasWidth: hatchSrc.Width,
                                canvasHeight: hatchSrc.Height,
                                brushState: sharedBrushState);
                        }
                    }
                }
            }

            if (isHumanize && !_haltRequested && sharedBrushState.TotalSwitchCount > 0)
            {
                await BrushToolHelper.ExecuteBrushSwitchAsync(
                    settings.TierSizeSecondary,
                    0,
                    settings,
                    sharedBrushState,
                    isHumanize: true,
                    strength,
                    rng,
                    shouldStop: () => _haltRequested,
                    isPaused: () => IsPaused,
                    onStatus: onStatus);
            }

            return (!_haltRequested, drawnCount);
        }
        finally
        {
            NativeInput.MouseUp(right: false);
            NativeInput.KeyReleased -= OnGlobalKeyReleased;
            IsRunning = false;
            IsPaused = false;
            SkipCurrentLayerRequested = false;
        }
    }

    private static void OnGlobalKeyReleased(object? sender, KeyboardHookEventArgs e)
    {
        var key = e.Data.KeyCode;
        if (key == StopHotkey)
        {
            Halt();
        }
        else if (key == PauseHotkey)
        {
            IsPaused = !IsPaused;
        }
        else if (key == SkipLayerHotkey)
        {
            RequestSkipLayer();
        }
    }
}
