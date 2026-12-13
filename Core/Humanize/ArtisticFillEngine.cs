using System;
using System.Collections.Generic;
using System.Numerics;
using SkiaSharp;

namespace AizoAutoDraw.Core.Humanize;

public static class ArtisticFillEngine
{
    private sealed class ZigZagChain
    {
        public int LastLineIndex;
        public float LastU1;
        public float LastU2;
        public bool ForwardNext;
        public List<Vector2> Points = new();
    }

    public static (byte[,] BoundaryMask, byte[,] InteriorMask) SplitBoundaryAndInterior(byte[,] mask)
    {
        if (mask is null)
            return (new byte[0, 0], new byte[0, 0]);

        int width = mask.GetLength(0);
        int height = mask.GetLength(1);
        var boundary = new byte[width, height];
        var interior = new byte[width, height];

        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (mask[x, y] == 0) continue;

            bool isBoundary = x == 0 || y == 0 || x == width - 1 || y == height - 1
                              || mask[x - 1, y] == 0 || mask[x + 1, y] == 0
                              || mask[x, y - 1] == 0 || mask[x, y + 1] == 0;
            if (isBoundary)
                boundary[x, y] = 1;
            else
                interior[x, y] = 1;
        }

        return (boundary, interior);
    }

    public static (byte[,] ThinMask, byte[,] ThickMask) SplitThinAndThickRegions(byte[,] fullMask)
    {
        if (fullMask is null)
            return (new byte[0, 0], new byte[0, 0]);

        int width = fullMask.GetLength(0);
        int height = fullMask.GetLength(1);
        var thinMask = new byte[width, height];
        var thickMask = new byte[width, height];
        if (width <= 0 || height <= 0)
            return (thinMask, thickMask);

        byte[,] eroded = ErodeByRadius(fullMask, width, height, radius: 2);

        // Keep only genuine solid filled areas (>= 36 eroded core pixels, i.e., >= ~10x10 px solid regions)
        // so 3-4 px curved/angled lines and intersections don't spawn tiny 5x5 thickMask holes & Pt 2/2 marker crumbs.
        const int minCorePixels = 36;
        var visited = new bool[width, height];
        var compPixels = new List<(int X, int Y)>(64);
        var queue = new Queue<(int X, int Y)>(64);
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (eroded[x, y] == 0 || visited[x, y]) continue;
            compPixels.Clear();
            queue.Clear();
            visited[x, y] = true;
            queue.Enqueue((x, y));

            while (queue.Count > 0)
            {
                var (cx, cy) = queue.Dequeue();
                compPixels.Add((cx, cy));
                for (int dy = -1; dy <= 1; dy++)
                {
                    int ny = cy + dy;
                    if (ny < 0 || ny >= height) continue;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        int nx = cx + dx;
                        if (nx < 0 || nx >= width) continue;
                        if (eroded[nx, ny] != 0 && !visited[nx, ny])
                        {
                            visited[nx, ny] = true;
                            queue.Enqueue((nx, ny));
                        }
                    }
                }
            }

            if (compPixels.Count < minCorePixels)
            {
                for (int i = 0; i < compPixels.Count; i++)
                    eroded[compPixels[i].X, compPixels[i].Y] = 0;
            }
        }

        byte[,] opened = DilateByRadius(eroded, width, height, radius: 2);

        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (fullMask[x, y] == 0) continue;
            if (opened[x, y] != 0)
                thickMask[x, y] = 1;
            else
                thinMask[x, y] = 1;
        }

        return (thinMask, thickMask);
    }

    public static List<HumanStroke> GenerateMarkerFillStrokes(
        byte[,] interiorMask,
        int scanlineStep = 3,
        double humanizeStrength = 0.5,
        int minStrokePoints = 4,
        Random? rng = null) =>
        GenerateMarkerFillStrokes(
            interiorMask,
            scanlineStep,
            humanizeStrength,
            minStrokePoints,
            rng,
            fillBrushDiameterPx: 0.0,
            fillBrushSize: null,
            fallbackBrushSize: null,
            fillTransparencyPct: null);

    public static List<HumanStroke> GenerateMarkerFillStrokes(
        byte[,] interiorMask,
        int scanlineStep,
        double humanizeStrength,
        int minStrokePoints,
        Random? rng,
        double fillBrushDiameterPx,
        double? fillBrushSize = null,
        double? fallbackBrushSize = null,
        int? fillTransparencyPct = null)
    {
        if (interiorMask is null)
            return new List<HumanStroke>();

        int width = interiorMask.GetLength(0);
        int height = interiorMask.GetLength(1);
        if (width <= 0 || height <= 0)
            return new List<HumanStroke>();

        int step = Math.Clamp(scanlineStep, 1, 14);
        double s = Math.Clamp(humanizeStrength, 0.0, 1.0);
        int minPts = Math.Max(1, minStrokePoints);
        var rand = rng ?? Random.Shared;

        // Brush-aware thick core fill + narrow-pocket fallback pass
        if (fillBrushDiameterPx >= 3.0)
        {
            int erodeRadius = Math.Clamp((int)Math.Floor(fillBrushDiameterPx * 0.42), 1, 20);
            int thickStep = Math.Max(step, (int)Math.Round(fillBrushDiameterPx * 0.60));
            byte[,] coreMask = ErodeByRadius(interiorMask, width, height, erodeRadius);

            var coreStrokes = GenerateMarkerFillPass(
                coreMask,
                width,
                height,
                thickStep,
                s,
                Math.Max(2, minPts),
                rand,
                alreadyEroded: true,
                targetBrushSize: fillBrushSize,
                targetTransparencyPct: fillTransparencyPct,
                fillBrushRadiusPx: erodeRadius);

            // Compute uncovered narrow/small pockets: originalMask AND NOT dilate(coreMask, erodeRadius)
            byte[,] covered = DilateByRadius(coreMask, width, height, erodeRadius);
            byte[,] uncovered = new byte[width, height];
            int uncoveredCount = 0;
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                if (interiorMask[x, y] != 0 && covered[x, y] == 0)
                {
                    uncovered[x, y] = 1;
                    uncoveredCount++;
                }
            }

            if (uncoveredCount >= minPts)
            {
                var pocketStrokes = GenerateMarkerFillPass(
                    uncovered,
                    width,
                    height,
                    step,
                    s,
                    Math.Min(minPts, 3),
                    rand,
                    alreadyEroded: false,
                    targetBrushSize: fallbackBrushSize ?? fillBrushSize,
                    targetTransparencyPct: fillTransparencyPct,
                    fillBrushRadiusPx: 1f);

                for (int i = 0; i < pocketStrokes.Count; i++)
                {
                    CsiCurveFitter.ClampPointsToMask(pocketStrokes[i].Points, interiorMask);
                    pocketStrokes[i].ArcLength = HumanStrokeGeometry.ComputeArcLength(pocketStrokes[i].Points);
                }

                int clusterOffset = coreStrokes.Count > 0 ? coreStrokes.Count : 0;
                for (int i = 0; i < pocketStrokes.Count; i++)
                    pocketStrokes[i].RegionClusterId += clusterOffset;

                coreStrokes.AddRange(pocketStrokes);
            }

            return coreStrokes;
        }

        return GenerateMarkerFillPass(
            interiorMask,
            width,
            height,
            step,
            s,
            minPts,
            rand,
            alreadyEroded: false,
            targetBrushSize: fillBrushSize,
            targetTransparencyPct: fillTransparencyPct,
            fillBrushRadiusPx: 1f);
    }

    private static List<HumanStroke> GenerateMarkerFillPass(
        byte[,] interiorMask,
        int width,
        int height,
        int step,
        double s,
        int minPts,
        Random rand,
        bool alreadyEroded,
        double? targetBrushSize,
        int? targetTransparencyPct,
        float fillBrushRadiusPx)
    {
        // 1. Find connected components on mask
        int[,] labels = new int[width, height];
        var components = new List<List<(int x, int y)>>();
        var queue = new Queue<(int x, int y)>();
        int[] dx = { 1, -1, 0, 0 };
        int[] dy = { 0, 0, 1, -1 };

        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (interiorMask[x, y] == 0 || labels[x, y] != 0) continue;

            int compId = components.Count + 1;
            var comp = new List<(int x, int y)>();
            labels[x, y] = compId;
            queue.Enqueue((x, y));

            while (queue.Count > 0)
            {
                var (cx, cy) = queue.Dequeue();
                comp.Add((cx, cy));
                for (int d = 0; d < 4; d++)
                {
                    int nx = cx + dx[d];
                    int ny = cy + dy[d];
                    if (nx < 0 || nx >= width || ny < 0 || ny >= height) continue;
                    if (interiorMask[nx, ny] != 0 && labels[nx, ny] == 0)
                    {
                        labels[nx, ny] = compId;
                        queue.Enqueue((nx, ny));
                    }
                }
            }

            if (comp.Count >= minPts)
                components.Add(comp);
        }

        if (components.Count == 0)
            return new List<HumanStroke>();

        // 2. Build 1-px eroded mask unless caller already eroded by brush radius
        byte[,]? erodedMask = alreadyEroded ? null : ErodeBy1Px(interiorMask, width, height);
        int[,] activeCompMask = new int[width, height];

        var compBounds = new List<(int compId, int minX, int minY, int maxX, int maxY, List<(int x, int y)> pixels)>(components.Count);

        for (int idx = 0; idx < components.Count; idx++)
        {
            int compId = idx + 1;
            var origPixels = components[idx];
            List<(int x, int y)> chosenPixels;

            if (alreadyEroded)
            {
                chosenPixels = origPixels;
            }
            else
            {
                var erodedPixels = new List<(int x, int y)>(origPixels.Count);
                for (int i = 0; i < origPixels.Count; i++)
                {
                    var (px, py) = origPixels[i];
                    if (erodedMask![px, py] != 0)
                        erodedPixels.Add((px, py));
                }

                // Fallback to original component pixels if 1-px erosion collapses a thin region
                chosenPixels = erodedPixels.Count >= Math.Max(minPts, 6) ? erodedPixels : origPixels;
            }

            int minX = width, minY = height, maxX = 0, maxY = 0;
            for (int i = 0; i < chosenPixels.Count; i++)
            {
                var (px, py) = chosenPixels[i];
                activeCompMask[px, py] = compId;
                if (px < minX) minX = px;
                if (px > maxX) maxX = px;
                if (py < minY) minY = py;
                if (py > maxY) maxY = py;
            }

            compBounds.Add((compId, minX, minY, maxX, maxY, chosenPixels));
        }

        // Order components top-to-bottom / left-to-right for natural painting progression
        compBounds.Sort((a, b) =>
        {
            float ay = (a.minY + a.maxY) * 0.5f;
            float by = (b.minY + b.maxY) * 0.5f;
            int cmpY = ay.CompareTo(by);
            if (cmpY != 0) return cmpY;
            return ((a.minX + a.maxX) * 0.5f).CompareTo((b.minX + b.maxX) * 0.5f);
        });

        var allStrokes = new List<HumanStroke>();

        for (int c = 0; c < compBounds.Count; c++)
        {
            var (compId, minX, minY, maxX, maxY, pixels) = compBounds[c];
            float angleRad = ChooseMarkerDiagonalAngle(pixels, rand);

            var compStrokes = TraceRotatedZigZagMarkerFills(
                activeCompMask,
                width,
                height,
                compId,
                minX,
                minY,
                maxX,
                maxY,
                angleRad,
                step,
                s,
                minPts,
                c,
                rand);

            // Narrow-channel & tiny-blob fallback: if a thin ribbon or small 1-4 px dot/glint
            // produced 0 rotated zigzag strokes, fall back to centerline skeleton or ordered pixel visit
            // strictly inside the component mask so tiny details are NEVER silently dropped.
            if (compStrokes.Count == 0 && !alreadyEroded)
            {
                var origComp = components[compId - 1];
                if (origComp.Count >= minPts)
                {
                    if (origComp.Count >= 4)
                    {
                        byte[,] singleCompMask = new byte[width, height];
                        for (int k = 0; k < origComp.Count; k++)
                            singleCompMask[origComp[k].x, origComp[k].y] = 1;

                        var thinChains = LineartExtractor.ExtractCenterlineSkeleton(singleCompMask, minContourLength: Math.Min(minPts, 2));
                        foreach (var chain in thinChains)
                        {
                            if (chain.Count < 2) continue;
                            compStrokes.Add(new HumanStroke
                            {
                                Points = chain,
                                Tier = StrokeTier.MarkerFill,
                                RegionClusterId = c,
                                ArcLength = HumanStrokeGeometry.ComputeArcLength(chain),
                                ImportanceScore = chain.Count,
                                AllowOvershoot = false,
                                SpeedMultiplier = 1.15
                            });
                        }
                    }

                    if (compStrokes.Count == 0)
                    {
                        var directPts = BuildOrderedPixelVisitStroke(origComp);
                        if (directPts.Count > 0)
                        {
                            compStrokes.Add(new HumanStroke
                            {
                                Points = directPts,
                                Tier = StrokeTier.MarkerFill,
                                RegionClusterId = c,
                                ArcLength = HumanStrokeGeometry.ComputeArcLength(directPts),
                                ImportanceScore = directPts.Count,
                                AllowOvershoot = false,
                                SpeedMultiplier = 1.00
                            });
                        }
                    }
                }
            }

            for (int i = 0; i < compStrokes.Count; i++)
            {
                CsiCurveFitter.ClampPointsToMask(compStrokes[i].Points, interiorMask);
                compStrokes[i].ArcLength = HumanStrokeGeometry.ComputeArcLength(compStrokes[i].Points);
                compStrokes[i].TargetBrushSize = targetBrushSize;
                compStrokes[i].TargetTransparencyPct = targetTransparencyPct;
                compStrokes[i].FillBrushRadiusPx = fillBrushRadiusPx;
            }

            allStrokes.AddRange(compStrokes);
        }

        return allStrokes;
    }

    public static unsafe List<HumanStroke> GenerateCrossHatchStrokes(
        SKBitmap sourceBitmap,
        int hatchDensity = 3,
        double humanizeStrength = 0.5,
        int minStrokePoints = 4,
        Random? rng = null)
    {
        if (sourceBitmap is null || sourceBitmap.Width < 2 || sourceBitmap.Height < 2)
            return new List<HumanStroke>();

        int density = Math.Clamp(hatchDensity, 1, 5);
        double s = Math.Clamp(humanizeStrength, 0.0, 1.0);
        int minPts = Math.Max(2, minStrokePoints);
        var rand = rng ?? Random.Shared;

        SKBitmap? converted = null;
        SKBitmap bgra = sourceBitmap;
        if (sourceBitmap.ColorType != SKColorType.Bgra8888)
        {
            converted = new SKBitmap(sourceBitmap.Width, sourceBitmap.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(converted);
            canvas.DrawBitmap(sourceBitmap, 0, 0);
            bgra = converted;
        }

        int width = bgra.Width;
        int height = bgra.Height;
        byte[,] maskMid = new byte[width, height];    // lum <= 195
        byte[,] maskDark = new byte[width, height];   // lum <= 140
        byte[,] maskDeep = new byte[width, height];   // lum < 85
        int countMid = 0, countDark = 0, countDeep = 0;

        try
        {
            byte* ptr = (byte*)bgra.GetPixels().ToPointer();
            int rowBytes = bgra.RowBytes;

            for (int y = 0; y < height; y++)
            {
                byte* row = ptr + y * rowBytes;
                for (int x = 0; x < width; x++)
                {
                    int off = x * 4;
                    byte b = row[off];
                    byte g = row[off + 1];
                    byte r = row[off + 2];
                    byte a = row[off + 3];

                    float lum = a < 128 ? 255f : (0.299f * r + 0.587f * g + 0.114f * b);
                    if (lum > 195f) continue;

                    maskMid[x, y] = 1;
                    countMid++;

                    if (lum <= 140f)
                    {
                        maskDark[x, y] = 1;
                        countDark++;
                    }
                    if (lum < 85f)
                    {
                        maskDeep[x, y] = 1;
                        countDeep++;
                    }
                }
            }
        }
        finally
        {
            converted?.Dispose();
        }

        if (countMid == 0)
            return new List<HumanStroke>();

        float baseStep = Math.Clamp(11.0f - density * 1.4f, 4.0f, 10.0f);
        float pass1Step = baseStep;
        float pass2Step = MathF.Max(3.2f, baseStep * 0.80f);
        float pass3Step = MathF.Max(2.5f, baseStep * 0.62f);

        var rawHatches = new List<HumanStroke>();

        // Pass 1: ~45 deg wide spacing for light-to-deep shadows (lum <= 195)
        float angle1 = (45f + (float)(rand.NextDouble() * 8.0 - 4.0)) * (MathF.PI / 180f);
        rawHatches.AddRange(TraceHatchPass(maskMid, width, height, angle1, pass1Step, s, minPts, rand));

        // Pass 2: ~135 deg crossing pass for mid-to-deep shadows (lum <= 140)
        if (countDark > 0)
        {
            float angle2 = (135f + (float)(rand.NextDouble() * 8.0 - 4.0)) * (MathF.PI / 180f);
            rawHatches.AddRange(TraceHatchPass(maskDark, width, height, angle2, pass2Step, s, minPts, rand));
        }

        // Pass 3: ~15 deg or ~75 deg tight pass for deep core shadows (lum < 85)
        if (countDeep > 0)
        {
            float base3 = rand.Next(2) == 0 ? 15f : 75f;
            float angle3 = (base3 + (float)(rand.NextDouble() * 8.0 - 4.0)) * (MathF.PI / 180f);
            rawHatches.AddRange(TraceHatchPass(maskDeep, width, height, angle3, pass3Step, s, minPts, rand));
        }

        if (rawHatches.Count == 0)
            return rawHatches;

        int nextClusterId = 1;
        return ArtistChoreographer.ClusterStrokesSpatially(rawHatches, width, height, s, ref nextClusterId, rand);
    }

    private static List<Vector2> BuildOrderedPixelVisitStroke(List<(int x, int y)> pixels)
    {
        int n = pixels.Count;
        if (n == 0)
            return new List<Vector2>();
        if (n == 1)
            return new List<Vector2> { new Vector2(pixels[0].x, pixels[0].y) };

        // Order pixels greedily by nearest neighbor starting from top-leftmost pixel
        int startIdx = 0;
        for (int i = 1; i < n; i++)
        {
            if (pixels[i].y < pixels[startIdx].y || (pixels[i].y == pixels[startIdx].y && pixels[i].x < pixels[startIdx].x))
                startIdx = i;
        }

        var used = new bool[n];
        var ordered = new List<Vector2>(n);
        int cur = startIdx;
        used[cur] = true;
        ordered.Add(new Vector2(pixels[cur].x, pixels[cur].y));

        for (int step = 1; step < n; step++)
        {
            int bestIdx = -1;
            int bestDistSq = int.MaxValue;
            int cx = pixels[cur].x;
            int cy = pixels[cur].y;

            for (int i = 0; i < n; i++)
            {
                if (used[i]) continue;
                int dx = pixels[i].x - cx;
                int dy = pixels[i].y - cy;
                int dSq = dx * dx + dy * dy;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestIdx = i;
                }
            }

            if (bestIdx < 0) break;
            used[bestIdx] = true;
            cur = bestIdx;
            ordered.Add(new Vector2(pixels[cur].x, pixels[cur].y));
        }

        return ordered;
    }

    private static byte[,] ErodeBy1Px(byte[,] mask, int width, int height)
    {
        var eroded = new byte[width, height];
        for (int y = 1; y < height - 1; y++)
        for (int x = 1; x < width - 1; x++)
        {
            if (mask[x, y] != 0 &&
                mask[x - 1, y] != 0 &&
                mask[x + 1, y] != 0 &&
                mask[x, y - 1] != 0 &&
                mask[x, y + 1] != 0)
            {
                eroded[x, y] = 1;
            }
        }
        return eroded;
    }

    private static byte[,] ErodeByRadius(byte[,] mask, int width, int height, int radius)
    {
        if (radius <= 1)
            return ErodeBy1Px(mask, width, height);

        // Fast exact Euclidean distance transform via 2-pass squared chamfer / disk test
        // Precompute disk offsets once for clean, exact circular erosion (radius <= 20)
        var offsets = BuildDiskOffsets(radius);
        var eroded = new byte[width, height];

        for (int y = radius; y < height - radius; y++)
        for (int x = radius; x < width - radius; x++)
        {
            if (mask[x, y] == 0) continue;
            bool allInside = true;
            for (int k = 0; k < offsets.Length; k++)
            {
                if (mask[x + offsets[k].dx, y + offsets[k].dy] == 0)
                {
                    allInside = false;
                    break;
                }
            }
            if (allInside)
                eroded[x, y] = 1;
        }

        return eroded;
    }

    private static byte[,] DilateByRadius(byte[,] mask, int width, int height, int radius)
    {
        var dilated = new byte[width, height];
        if (radius <= 0)
        {
            Array.Copy(mask, dilated, mask.Length);
            return dilated;
        }

        var offsets = BuildDiskOffsets(radius);
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (mask[x, y] == 0) continue;
            for (int k = 0; k < offsets.Length; k++)
            {
                int nx = x + offsets[k].dx;
                int ny = y + offsets[k].dy;
                if (nx >= 0 && nx < width && ny >= 0 && ny < height)
                    dilated[nx, ny] = 1;
            }
        }

        return dilated;
    }

    private static (int dx, int dy)[] BuildDiskOffsets(int radius)
    {
        int r2 = radius * radius;
        var list = new List<(int dx, int dy)>((2 * radius + 1) * (2 * radius + 1));
        for (int dy = -radius; dy <= radius; dy++)
        for (int dx = -radius; dx <= radius; dx++)
        {
            if (dx * dx + dy * dy <= r2)
                list.Add((dx, dy));
        }
        return list.ToArray();
    }

    private static float ChooseMarkerDiagonalAngle(List<(int x, int y)> pixels, Random rand)
    {
        // Compute 2D PCA covariance to check if the region has a clear minor axis
        double meanX = 0.0, meanY = 0.0;
        for (int i = 0; i < pixels.Count; i++)
        {
            meanX += pixels[i].x;
            meanY += pixels[i].y;
        }
        meanX /= pixels.Count;
        meanY /= pixels.Count;

        double sxx = 0.0, syy = 0.0, sxy = 0.0;
        for (int i = 0; i < pixels.Count; i++)
        {
            double dx = pixels[i].x - meanX;
            double dy = pixels[i].y - meanY;
            sxx += dx * dx;
            syy += dy * dy;
            sxy += dx * dy;
        }

        double trace = sxx + syy;
        double det = sxx * syy - sxy * sxy;
        double disc = Math.Sqrt(Math.Max(0.0, trace * trace * 0.25 - det));
        double lambdaMax = trace * 0.5 + disc;
        double lambdaMin = Math.Max(1e-6, trace * 0.5 - disc);

        double angleDeg;
        if (lambdaMax / lambdaMin > 2.2)
        {
            // Minor PCA axis is perpendicular to major eigenvector
            double majorRad = 0.5 * Math.Atan2(2.0 * sxy, sxx - syy);
            double minorDeg = (majorRad + Math.PI * 0.5) * (180.0 / Math.PI);
            minorDeg = ((minorDeg % 180.0) + 180.0) % 180.0;

            // Never use flat horizontal (0 deg / 180 deg)
            if (minorDeg < 22.0 || minorDeg > 158.0)
                angleDeg = 35.0 + rand.NextDouble() * 20.0;
            else
                angleDeg = minorDeg;
        }
        else
        {
            // Natural artist diagonal (35-55 deg or 125-145 deg)
            angleDeg = rand.Next(2) == 0
                ? (35.0 + rand.NextDouble() * 20.0)
                : (125.0 + rand.NextDouble() * 20.0);
        }

        // Apply +/- 6 deg organic variation while staying away from horizontal 0 deg
        angleDeg += rand.NextDouble() * 12.0 - 6.0;
        angleDeg = ((angleDeg % 180.0) + 180.0) % 180.0;
        if (angleDeg < 20.0) angleDeg = 35.0 + rand.NextDouble() * 12.0;
        if (angleDeg > 160.0) angleDeg = 133.0 + rand.NextDouble() * 12.0;

        return (float)(angleDeg * (Math.PI / 180.0));
    }

    private static List<HumanStroke> TraceRotatedZigZagMarkerFills(
        int[,] compMask,
        int width,
        int height,
        int compId,
        int minX,
        int minY,
        int maxX,
        int maxY,
        float angleRad,
        int scanlineStep,
        double strength,
        int minPts,
        int clusterId,
        Random rand)
    {
        Vector2 dirU = new(MathF.Cos(angleRad), MathF.Sin(angleRad));
        Vector2 dirV = new(-dirU.Y, dirU.X);

        Span<Vector2> corners = stackalloc Vector2[4]
        {
            new Vector2(minX, minY),
            new Vector2(maxX, minY),
            new Vector2(minX, maxY),
            new Vector2(maxX, maxY)
        };

        float uMin = float.MaxValue, uMax = float.MinValue;
        float vMin = float.MaxValue, vMax = float.MinValue;
        for (int i = 0; i < 4; i++)
        {
            float cu = Vector2.Dot(corners[i], dirU);
            float cv = Vector2.Dot(corners[i], dirV);
            if (cu < uMin) uMin = cu;
            if (cu > uMax) uMax = cu;
            if (cv < vMin) vMin = cv;
            if (cv > vMax) vMax = cv;
        }

        var activeChains = new List<ZigZagChain>();
        var finishedChains = new List<ZigZagChain>();
        float maxTurnJump = scanlineStep * 3.5f + 8.0f;

        int lineIdx = 0;
        float v = vMin;
        while (v <= vMax + 0.5f)
        {
            var runs = new List<(float u1, float u2)>();
            bool inRun = false;
            float runStart = 0f;
            float lastInside = 0f;

            for (float u = uMin; u <= uMax + 0.5f; u += 1.0f)
            {
                Vector2 p = u * dirU + v * dirV;
                int ix = (int)MathF.Round(p.X);
                int iy = (int)MathF.Round(p.Y);
                bool inside = ix >= 0 && ix < width && iy >= 0 && iy < height && compMask[ix, iy] == compId;

                if (inside)
                {
                    if (!inRun)
                    {
                        inRun = true;
                        runStart = u;
                    }
                    lastInside = u;
                }
                else if (inRun)
                {
                    if (lastInside - runStart >= 1.5f)
                        runs.Add((runStart, lastInside));
                    inRun = false;
                }
            }
            if (inRun && lastInside - runStart >= 1.5f)
                runs.Add((runStart, lastInside));

            var usedChains = new HashSet<int>();
            var nextActive = new List<ZigZagChain>();

            for (int r = 0; r < runs.Count; r++)
            {
                var (u1, u2) = runs[r];
                int bestIdx = -1;
                float bestScore = float.MaxValue;

                for (int c = 0; c < activeChains.Count; c++)
                {
                    if (usedChains.Contains(c)) continue;
                    var chain = activeChains[c];
                    if (chain.LastLineIndex != lineIdx - 1) continue;

                    // Require horizontal overlap in u-frame
                    if (u1 <= chain.LastU2 + 4f && u2 >= chain.LastU1 - 4f)
                    {
                        Vector2 prevEnd = chain.Points[^1];
                        Vector2 nextStart = (chain.ForwardNext ? u1 : u2) * dirU + v * dirV;
                        float jumpDist = Vector2.Distance(prevEnd, nextStart);
                        if (jumpDist <= maxTurnJump && SegmentStaysInsideMask(compMask, width, height, compId, prevEnd, nextStart))
                        {
                            if (jumpDist < bestScore)
                            {
                                bestScore = jumpDist;
                                bestIdx = c;
                            }
                        }
                    }
                }

                if (bestIdx >= 0)
                {
                    usedChains.Add(bestIdx);
                    var chain = activeChains[bestIdx];
                    AppendCurvedMarkerSpan(chain.Points, dirU, dirV, v, u1, u2, chain.ForwardNext, strength, rand);
                    chain.LastLineIndex = lineIdx;
                    chain.LastU1 = u1;
                    chain.LastU2 = u2;
                    chain.ForwardNext = !chain.ForwardNext;
                    nextActive.Add(chain);
                }
                else
                {
                    var chain = new ZigZagChain
                    {
                        LastLineIndex = lineIdx,
                        LastU1 = u1,
                        LastU2 = u2,
                        ForwardNext = false
                    };
                    AppendCurvedMarkerSpan(chain.Points, dirU, dirV, v, u1, u2, forward: true, strength, rand);
                    nextActive.Add(chain);
                }
            }

            for (int c = 0; c < activeChains.Count; c++)
            {
                if (!usedChains.Contains(c))
                    finishedChains.Add(activeChains[c]);
            }

            activeChains = nextActive;
            lineIdx++;

            // +/- 15% organic scanline spacing variance
            float jitteredStep = MathF.Max(1f, scanlineStep * (0.85f + 0.30f * (float)rand.NextDouble()));
            v += jitteredStep;
        }

        finishedChains.AddRange(activeChains);

        var strokes = new List<HumanStroke>(finishedChains.Count);
        for (int i = 0; i < finishedChains.Count; i++)
        {
            var pts = finishedChains[i].Points;
            if (pts.Count < minPts) continue;

            float arcLen = HumanStrokeGeometry.ComputeArcLength(pts);
            strokes.Add(new HumanStroke
            {
                Points = pts,
                Tier = StrokeTier.MarkerFill,
                RegionClusterId = clusterId,
                ArcLength = arcLen,
                ImportanceScore = 0.5f,
                AllowOvershoot = true,
                SpeedMultiplier = 1.25
            });
        }

        return strokes;
    }

    private static void AppendCurvedMarkerSpan(
        List<Vector2> dest,
        Vector2 dirU,
        Vector2 dirV,
        float v,
        float u1,
        float u2,
        bool forward,
        double strength,
        Random rand)
    {
        float startU = forward ? u1 : u2;
        float endU = forward ? u2 : u1;
        float spanLen = MathF.Abs(endU - startU);

        Vector2 pStart = startU * dirU + v * dirV;
        Vector2 pEnd = endU * dirU + v * dirV;

        if (spanLen < 4f)
        {
            if (dest.Count == 0 || Vector2.DistanceSquared(dest[^1], pStart) > 0.25f)
                dest.Add(pStart);
            dest.Add(pEnd);
            return;
        }

        // Subtle organic wrist bow along the marker pass
        float bow = (float)((rand.NextDouble() * 2.0 - 1.0) * (0.35 + 0.85 * strength) * MathF.Min(1f, spanLen / 35f));
        Vector2 pMid = ((startU + endU) * 0.5f) * dirU + (v + bow) * dirV;

        int segments = Math.Clamp((int)MathF.Ceiling(spanLen / 2.8f), 2, 48);
        for (int i = 0; i <= segments; i++)
        {
            float t = i / (float)segments;
            float omt = 1f - t;
            Vector2 pt = (omt * omt) * pStart + (2f * omt * t) * pMid + (t * t) * pEnd;
            if (i == 0 && dest.Count > 0 && Vector2.DistanceSquared(dest[^1], pt) <= 0.25f)
                continue;
            dest.Add(pt);
        }
    }

    private static bool SegmentStaysInsideMask(
        int[,] compMask,
        int width,
        int height,
        int compId,
        Vector2 a,
        Vector2 b)
    {
        float dist = Vector2.Distance(a, b);
        int samples = Math.Clamp((int)MathF.Ceiling(dist * 0.6f), 2, 16);
        for (int i = 1; i < samples; i++)
        {
            Vector2 p = Vector2.Lerp(a, b, i / (float)samples);
            int ix = (int)MathF.Round(p.X);
            int iy = (int)MathF.Round(p.Y);
            if (ix < 0 || ix >= width || iy < 0 || iy >= height || compMask[ix, iy] != compId)
                return false;
        }
        return true;
    }

    private static List<HumanStroke> TraceHatchPass(
        byte[,] tonalMask,
        int width,
        int height,
        float angleRad,
        float spacingPx,
        double strength,
        int minPts,
        Random rand)
    {
        Vector2 dirU = new(MathF.Cos(angleRad), MathF.Sin(angleRad));
        Vector2 dirV = new(-dirU.Y, dirU.X);

        Span<Vector2> corners = stackalloc Vector2[4]
        {
            new Vector2(0, 0),
            new Vector2(width - 1, 0),
            new Vector2(0, height - 1),
            new Vector2(width - 1, height - 1)
        };

        float uMin = float.MaxValue, uMax = float.MinValue;
        float vMin = float.MaxValue, vMax = float.MinValue;
        for (int i = 0; i < 4; i++)
        {
            float cu = Vector2.Dot(corners[i], dirU);
            float cv = Vector2.Dot(corners[i], dirV);
            if (cu < uMin) uMin = cu;
            if (cu > uMax) uMax = cu;
            if (cv < vMin) vMin = cv;
            if (cv > vMax) vMax = cv;
        }

        float minRunLen = MathF.Max(3.5f, minPts * 1.4f);
        var strokes = new List<HumanStroke>();

        float v = vMin + (float)(rand.NextDouble() * spacingPx * 0.5);
        while (v <= vMax)
        {
            bool inRun = false;
            float runStart = 0f;
            float lastInside = 0f;

            for (float u = uMin; u <= uMax; u += 1.0f)
            {
                Vector2 p = u * dirU + v * dirV;
                int ix = (int)MathF.Round(p.X);
                int iy = (int)MathF.Round(p.Y);
                bool inside = ix >= 0 && ix < width && iy >= 0 && iy < height && tonalMask[ix, iy] != 0;

                if (inside)
                {
                    if (!inRun)
                    {
                        inRun = true;
                        runStart = u;
                    }
                    lastInside = u;
                }
                else if (inRun)
                {
                    if (lastInside - runStart >= minRunLen)
                    {
                        var st = BuildCurvedHatchStroke(dirU, dirV, v, runStart, lastInside, strength, minPts, rand);
                        if (st is not null) strokes.Add(st);
                    }
                    inRun = false;
                }
            }

            if (inRun && lastInside - runStart >= minRunLen)
            {
                var st = BuildCurvedHatchStroke(dirU, dirV, v, runStart, lastInside, strength, minPts, rand);
                if (st is not null) strokes.Add(st);
            }

            v += MathF.Max(1.5f, spacingPx * (0.86f + 0.28f * (float)rand.NextDouble()));
        }

        return strokes;
    }

    private static HumanStroke? BuildCurvedHatchStroke(
        Vector2 dirU,
        Vector2 dirV,
        float v,
        float u1,
        float u2,
        double strength,
        int minPts,
        Random rand)
    {
        float len = u2 - u1;
        Vector2 p0 = u1 * dirU + v * dirV;
        Vector2 p2 = u2 * dirU + v * dirV;

        // Ergonomic pull preference: top-to-bottom (+Y), left-to-right (+X)
        Vector2 span = p2 - p0;
        if (span.Y * 0.65f + span.X * 0.35f < 0f)
            (p0, p2) = (p2, p0);

        float bow = (float)((rand.NextDouble() * 2.0 - 1.0) * (0.45 + 1.15 * strength) * MathF.Min(1f, len / 30f));
        Vector2 p1 = 0.5f * (p0 + p2) + dirV * bow;

        int segments = Math.Clamp((int)MathF.Ceiling(len / 2.2f), minPts - 1, 64);
        var pts = new List<Vector2>(segments + 1);
        for (int i = 0; i <= segments; i++)
        {
            float t = i / (float)segments;
            float omt = 1f - t;
            pts.Add((omt * omt) * p0 + (2f * omt * t) * p1 + (t * t) * p2);
        }

        if (pts.Count < minPts)
            return null;

        return new HumanStroke
        {
            Points = pts,
            Tier = StrokeTier.CrossHatch,
            RegionClusterId = 0,
            ArcLength = HumanStrokeGeometry.ComputeArcLength(pts),
            ImportanceScore = 0.3f,
            AllowOvershoot = true,
            SpeedMultiplier = 1.15
        };
    }
}
