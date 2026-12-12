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

    public static List<List<Vector2>> GenerateDfsStrokes(byte[,] sourceMask, int minChunkPixels = 1, bool edgeOnly = false)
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

                // Classic DFS: preserve every connected 1-px step so Roblox draws crisp continuous lines
                if (path.Count >= Math.Min(3, Math.Max(1, minChunkPixels)))
                    strokes.Add(path);
            }
        }

        return OrderStrokesNearestNeighbor(strokes);
    }

    public static List<List<Vector2>> BuildStrokes(
        SKBitmap maskBitmap,
        bool isColorMask,
        DrawAlgorithm algo,
        int minChunkPixels,
        int scanlineStep,
        DrawMode mode = DrawMode.Bot,
        double humanizeStrength = 0.5,
        Random? rng = null)
    {
        byte[,] mask = ScanMask(maskBitmap, isColorMask);
        var strokes = algo switch
        {
            DrawAlgorithm.FastFillZigZag => GenerateScanlineStrokes(mask, scanlineStep, minChunkPixels),
            DrawAlgorithm.EdgeOutline => GenerateDfsStrokes(mask, minChunkPixels, edgeOnly: true),
            _ => GenerateDfsStrokes(mask, minChunkPixels, edgeOnly: false)
        };

        if (mode == DrawMode.Humanize)
            return HumanizeStrokeOrderAndSegmentation(strokes, humanizeStrength, rng);

        return strokes;
    }

    public static int EstimateStrokeCount(
        SKBitmap maskBitmap,
        bool isColorMask,
        DrawAlgorithm algo,
        int minChunkPixels,
        int scanlineStep,
        DrawMode mode = DrawMode.Bot,
        double humanizeStrength = 0.5) =>
        BuildStrokes(
            maskBitmap,
            isColorMask,
            algo,
            minChunkPixels,
            scanlineStep,
            mode,
            humanizeStrength,
            mode == DrawMode.Humanize ? new Random(42) : null).Count;

    public static List<Vector2> BuildHumanizedArc(
        Vector2 from,
        Vector2 to,
        double strength = 0.5,
        Random? rng = null)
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

        float minFraction = 0.06f + 0.06f * (float)s;
        float maxFraction = 0.12f + 0.18f * (float)s;
        float fraction = minFraction + (float)rand.NextDouble() * (maxFraction - minFraction);
        float maxAbsOffset = 20f + 55f * (float)s;
        float offset = MathF.Min(dist * fraction, maxAbsOffset);

        float alongT = 0.35f + (float)rand.NextDouble() * 0.30f;
        Vector2 control = Vector2.Lerp(from, to, alongT) + perp * (sign * offset);

        var arc = new List<Vector2>(steps + 1) { from };
        for (int i = 1; i < steps; i++)
        {
            float u = i / (float)steps;
            float t = 0.5f * (1f - MathF.Cos(MathF.PI * u)); // ease-in-out
            float omt = 1f - t;
            Vector2 pt = (omt * omt) * from + (2f * omt * t) * control + (t * t) * to;
            arc.Add(pt);
        }
        arc.Add(to);
        return arc;
    }

    public static List<Vector2> HumanizeStrokePath(
        IReadOnlyList<Vector2> stroke,
        double strength = 0.5,
        Random? rng = null)
    {
        if (stroke is null || stroke.Count == 0)
            return new List<Vector2>();
        if (stroke.Count <= 2)
            return new List<Vector2>(stroke);

        int count = stroke.Count;
        float[] cumLen = new float[count];
        cumLen[0] = 0f;
        for (int i = 1; i < count; i++)
            cumLen[i] = cumLen[i - 1] + Vector2.Distance(stroke[i - 1], stroke[i]);

        float totalLen = cumLen[count - 1];
        if (totalLen < 2f)
            return new List<Vector2>(stroke);

        var rand = rng ?? Random.Shared;
        double s = Math.Clamp(strength, 0.1, 1.0);
        float lenScale = MathF.Min(1f, totalLen / 18f);
        float baseAmp = (float)(0.35 + 1.05 * s) * (0.80f + 0.20f * (float)rand.NextDouble()) * lenScale;

        float cycles = Math.Clamp(totalLen / 110f, 0.75f, 3.0f);
        float sign = rand.Next(2) == 0 ? 1f : -1f;
        float phase1 = (float)(rand.NextDouble() * Math.PI * 2.0);
        float phase2 = (float)(rand.NextDouble() * Math.PI * 2.0);

        var result = new List<Vector2>(count) { stroke[0] };
        for (int i = 1; i < count - 1; i++)
        {
            Vector2 tangent = stroke[i + 1] - stroke[i - 1];
            float tLen = tangent.Length();
            if (tLen < 1e-4f)
            {
                tangent = stroke[i] - stroke[i - 1];
                tLen = tangent.Length();
            }
            if (tLen < 1e-4f)
            {
                tangent = stroke[i + 1] - stroke[i];
                tLen = tangent.Length();
            }
            if (tLen < 1e-4f)
            {
                result.Add(stroke[i]);
                continue;
            }

            Vector2 perp = new(-tangent.Y / tLen, tangent.X / tLen);
            float u = cumLen[i] / totalLen;
            float envelope = MathF.Sin(MathF.PI * u); // 0 at both endpoints, 1 in middle
            float wave = 0.35f * sign
                       + 0.45f * MathF.Sin(2f * MathF.PI * cycles * u + phase1)
                       + 0.20f * MathF.Sin(2f * MathF.PI * (cycles * 1.7f) * u + phase2);

            result.Add(stroke[i] + perp * (baseAmp * envelope * wave));
        }

        result.Add(stroke[count - 1]);
        return result;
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
        Random? rng = null)
    {
        if (baseDelayTicks <= 0)
            return 0L;

        var rand = rng ?? Random.Shared;
        double s = Math.Clamp(strength, 0.1, 1.0);
        double corner = Math.Clamp(cornerFactor, 0.0, 1.0);
        double u = totalSteps <= 1
            ? 0.5
            : Math.Clamp(stepIndex / (double)(totalSteps - 1), 0.0, 1.0);

        // Bell-curve speed profile: fluid through middle, naturally slower at launch & brake
        double centered = 2.0 * u - 1.0;
        double edgeFactor = centered * centered;

        double midMul = 1.05 + 0.08 * s;
        double edgeAdd = (0.35 + 0.35 * s) * edgeFactor;
        double cornerAdd = (0.25 + 0.40 * s) * corner;

        // Triangular jitter centered at 0 (~+/-20% natural variance)
        double jitterRange = 0.14 + 0.12 * s;
        double tri = rand.NextDouble() + rand.NextDouble() - 1.0;
        double jitterMul = 1.0 + tri * jitterRange;

        double totalMul = Math.Clamp((midMul + edgeAdd + cornerAdd) * jitterMul, 0.72, 2.8);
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

        if (segments.Count == 1)
        {
            if (segments[0].Count >= 2 && rand.NextDouble() < 0.15 + 0.30 * s)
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
        if (firstStroke.Count >= 2 && rand.NextDouble() < 0.15 + 0.30 * s)
            firstStroke.Reverse();

        var ordered = new List<List<Vector2>>(segments.Count) { firstStroke };
        Vector2 curEnd = firstStroke[^1];

        // 3. Organic region-by-region ordering: pick among top 2-3 nearest (weighted toward closest)
        double reverseChance = 0.12 + 0.16 * s;

        for (int step = 1; step < segments.Count; step++)
        {
            int idx0 = -1, idx1 = -1, idx2 = -1;
            float d0 = float.MaxValue, d1 = float.MaxValue, d2 = float.MaxValue;
            bool rev0 = false, rev1 = false, rev2 = false;

            for (int i = 0; i < segments.Count; i++)
            {
                if (used[i]) continue;
                var cand = segments[i];
                float dStart = Vector2.DistanceSquared(curEnd, cand[0]);
                float dEnd = Vector2.DistanceSquared(curEnd, cand[^1]);
                bool prefRev = dEnd < dStart;
                float bestD = prefRev ? dEnd : dStart;

                if (bestD < d0)
                {
                    idx2 = idx1; d2 = d1; rev2 = rev1;
                    idx1 = idx0; d1 = d0; rev1 = rev0;
                    idx0 = i; d0 = bestD; rev0 = prefRev;
                }
                else if (bestD < d1)
                {
                    idx2 = idx1; d2 = d1; rev2 = rev1;
                    idx1 = i; d1 = bestD; rev1 = prefRev;
                }
                else if (bestD < d2)
                {
                    idx2 = i; d2 = bestD; rev2 = prefRev;
                }
            }

            if (idx0 < 0) break;

            float maxLocalDist = MathF.Max(45f, MathF.Sqrt(d0) * 3.0f);
            float maxLocalDistSq = maxLocalDist * maxLocalDist;

            int candCount = 1;
            if (idx1 >= 0 && d1 <= maxLocalDistSq) candCount = 2;
            if (candCount == 2 && idx2 >= 0 && d2 <= maxLocalDistSq) candCount = 3;

            int chosenSlot = PickWeightedSlot(candCount, s, rand);
            int chosenIdx = chosenSlot == 0 ? idx0 : (chosenSlot == 1 ? idx1 : idx2);
            bool chosenRev = chosenSlot == 0 ? rev0 : (chosenSlot == 1 ? rev1 : rev2);

            used[chosenIdx] = true;
            var chosen = segments[chosenIdx];

            // Occasionally reverse medium/short strokes for natural sketching flow
            if (chosen.Count >= 2 &&
                Vector2.Distance(chosen[0], chosen[^1]) < 160f &&
                rand.NextDouble() < reverseChance)
            {
                chosenRev = !chosenRev;
            }

            if (chosenRev)
                chosen.Reverse();

            ordered.Add(chosen);
            curEnd = chosen[^1];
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

        // Classic 1000 ms Roblox Free Draw bypass:
        // Enforce a full >= 1000 ms minimum cooldown per stroke (or ClickDelayMs if higher)
        // so consecutive line commits never trigger "You're making lines too fast. Please slow down."
        int classicFloor = Math.Max(baseCooldown, 1000);

        // Extra gentle breather every 10 strokes if a burst of very short strokes occurred
        if (strokeIndex >= 0 && (strokeIndex + 1) % 10 == 0 && (strokeElapsedMs < 200.0 || strokePointCount < 25))
        {
            classicFloor += 150;
        }

        if (!isHumanize)
            return classicFloor;

        // Humanize mode adds light positive jitter strictly at or above the 1000 ms floor
        double extraJitter = rand!.NextDouble() * (60.0 + 90.0 * strength);
        return classicFloor + (int)Math.Round(extraJitter);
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
            bool isHumanize = settings.Mode == DrawMode.Humanize;
            double strength = Math.Clamp(settings.HumanizeStrength, 0.1, 1.0);
            Random? rng = isHumanize ? new Random() : null;

            int minPx = isColorMask ? settings.MinChunkPixels : Math.Max(1, settings.MinChunkPixels / 2);
            var strokes = BuildStrokes(
                maskBitmap,
                isColorMask,
                settings.Algorithm,
                minPx,
                settings.ScanlineStep,
                settings.Mode,
                strength,
                rng);

            if (settings.FreeDrawBypass)
                strokes = EnforceFreeDrawMaxStrokeLength(strokes, maxPointsPerStroke: 250);

            long baseStepTicks = Math.Max(1000L, settings.IntervalTicks);
            int strokesSincePause = 0;
            int nextMicroPauseAt = isHumanize ? rng!.Next(12, 21) : int.MaxValue;

            for (int sIdx = 0; sIdx < strokes.Count; sIdx++)
            {
                if (_haltRequested) break;

                var rawStroke = strokes[sIdx];
                if (rawStroke.Count == 0) continue;

                var stroke = isHumanize
                    ? HumanizeStrokePath(rawStroke, strength, rng)
                    : rawStroke;

                var sw = Stopwatch.StartNew();
                bool isDown = false;
                int bypassSplitAt = isHumanize ? rng!.Next(7200, 8001) : 8000;

                for (int pIdx = 0; pIdx < stroke.Count; pIdx++)
                {
                    if (_haltRequested) break;

                    int x = isHumanize
                        ? (int)MathF.Round(origin.X + stroke[pIdx].X)
                        : (int)(origin.X + stroke[pIdx].X);
                    int y = isHumanize
                        ? (int)MathF.Round(origin.Y + stroke[pIdx].Y)
                        : (int)(origin.Y + stroke[pIdx].Y);

                    if (pIdx == 0 || pIdx == stroke.Count - 1 || pIdx % 25 == 0)
                    {
                        onStatus?.Invoke($"{prefix}Stroke {sIdx + 1}/{strokes.Count}\nPoint {pIdx + 1}/{stroke.Count}");
                    }

                    if (!isDown)
                    {
                        isDown = true;
                        Vector2 curPos = NativeInput.MousePos;
                        Vector2 targetPos = new(x, y);

                        if (isHumanize)
                        {
                            var arc = BuildHumanizedArc(curPos, targetPos, strength, rng);
                            int subSteps = Vector2.Distance(curPos, targetPos) >= 15f ? 3 : 1;
                            int totalMicro = Math.Max(1, (arc.Count - 1) * subSteps);
                            int microIdx = 0;

                            for (int i = 1; i < arc.Count && !_haltRequested; i++)
                            {
                                Vector2 segStart = arc[i - 1];
                                Vector2 segEnd = arc[i];
                                for (int sub = 1; sub <= subSteps; sub++)
                                {
                                    if (_haltRequested) break;
                                    var pt = sub == subSteps
                                        ? segEnd
                                        : Vector2.Lerp(segStart, segEnd, sub / (float)subSteps);
                                    NativeInput.MoveTo((int)MathF.Round(pt.X), (int)MathF.Round(pt.Y));
                                    double u = totalMicro > 1 ? microIdx / (double)(totalMicro - 1) : 0.5;
                                    double edge = (2.0 * u - 1.0) * (2.0 * u - 1.0);
                                    long arcTick = (long)Math.Round((24_000.0 + 12_000.0 * edge) * (0.88 + rng!.NextDouble() * 0.24));
                                    await NativeInput.WaitTicks(arcTick);
                                    microIdx++;
                                }
                            }

                            if (_haltRequested) break;

                            // Classic reliable mouse-down settle + 1px wake nudge for Roblox 60 Hz input loop
                            NativeInput.MoveTo(x, y);
                            await NativeInput.WaitMs(8.0 + rng!.NextDouble() * 6.0);
                            NativeInput.MouseDown(right: false);
                            await NativeInput.WaitMs(32.0 + rng.NextDouble() * 10.0);

                            NativeInput.MoveTo(Math.Max(0, x - 1), y);
                            await NativeInput.WaitMs(5.0 + rng.NextDouble() * 4.0);
                            NativeInput.MoveTo(x, y);
                            await NativeInput.WaitMs(5.0 + rng.NextDouble() * 4.0);
                        }
                        else
                        {
                            // Classic smooth multi-step lerp (~80-100 micro-steps for non-trivial jumps, ~160-200 ms)
                            float dist = Vector2.Distance(curPos, targetPos);
                            int lerpSteps = dist < 10f
                                ? Math.Max(4, (int)MathF.Ceiling(dist))
                                : Math.Clamp((int)MathF.Round(70f + dist * 0.15f), 80, 100);

                            for (int i = 1; i <= lerpSteps; i++)
                            {
                                if (_haltRequested) break;
                                var pt = Vector2.Lerp(curPos, targetPos, i / (float)lerpSteps);
                                NativeInput.MoveTo((int)MathF.Round(pt.X), (int)MathF.Round(pt.Y));
                                await NativeInput.WaitTicks(20_000L);
                            }

                            if (_haltRequested) break;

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
                        onStatus?.Invoke($"{prefix}PAUSED (Press \\ to resume)");
                        while (IsPaused && !_haltRequested)
                            await NativeInput.WaitMs(50);
                        if (_haltRequested) break;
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
                        double cornerFactor = ComputeCornerFactor(stroke, pIdx);
                        long humanTicks = ComputeHumanStepDelayTicks(baseStepTicks, pIdx, stroke.Count, cornerFactor, strength, rng);
                        await NativeInput.WaitTicks(humanTicks);
                    }
                    else
                    {
                        await NativeInput.WaitTicks(baseStepTicks);
                    }
                }

                if (isHumanize)
                {
                    if (!_haltRequested)
                        await NativeInput.WaitMs(18.0 + rng!.NextDouble() * 6.0);
                    NativeInput.MouseUp(right: false);
                }
                else
                {
                    if (!_haltRequested)
                        await NativeInput.WaitMs(20);
                    NativeInput.MouseUp(right: false);
                }

                if (!_haltRequested)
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

                if (isHumanize && !_haltRequested && sIdx + 1 < strokes.Count)
                {
                    strokesSincePause++;
                    if (strokesSincePause >= nextMicroPauseAt)
                    {
                        double microPauseMs = 50.0 + rng!.NextDouble() * 80.0;
                        await NativeInput.WaitMs(microPauseMs);
                        strokesSincePause = 0;
                        nextMicroPauseAt = rng.Next(12, 21);
                    }
                }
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
            bool isHumanize = settings.Mode == DrawMode.Humanize;
            double strength = Math.Clamp(settings.HumanizeStrength, 0.1, 1.0);
            Random? rng = isHumanize ? new Random() : null;

            for (int i = 0; i < activeLayers.Count; i++)
            {
                if (_haltRequested) break;

                var layer = activeLayers[i];
                string header = $"Layer {i + 1}/{activeLayers.Count} ({layer.DisplayHex})";
                onStatus?.Invoke($"{header}\nSwitching color...");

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
                        if (_haltRequested) break;
                        await step.ExecuteAsync(humanize: isHumanize, humanizeStrength: strength, rng: rng);
                        double stepDelay = Math.Max(15, step.DelayMs);
                        if (isHumanize)
                            stepDelay = Math.Max(15.0, stepDelay * (0.85 + rng!.NextDouble() * 0.40));
                        await NativeInput.WaitMs(stepDelay);
                    }

                    if (!_haltRequested)
                    {
                        double actualSwitch = isHumanize
                            ? Math.Max(50.0, switchDelay * (0.90 + rng!.NextDouble() * 0.28))
                            : switchDelay;
                        await NativeInput.WaitMs(actualSwitch);
                    }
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
