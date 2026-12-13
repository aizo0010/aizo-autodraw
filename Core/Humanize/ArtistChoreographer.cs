using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace AizoAutoDraw.Core.Humanize;

public static class ArtistChoreographer
{
    public static List<HumanStroke> ChoreographStrokes(
        IReadOnlyList<HumanStroke> strokes,
        int canvasWidth,
        int canvasHeight,
        double humanizeStrength = 0.5,
        bool includeGesturePass = false,
        Random? rng = null,
        bool connectedFormOrder = false,
        Vector2? manualStartAnchorPx = null)
    {
        if (strokes is null || strokes.Count == 0)
            return new List<HumanStroke>();

        double s = Math.Clamp(humanizeStrength, 0.0, 1.0);
        var rand = rng ?? Random.Shared;

        // Clone valid strokes so caller lists are never mutated in place
        var items = new List<HumanStroke>(strokes.Count);
        for (int i = 0; i < strokes.Count; i++)
        {
            var src = strokes[i];
            if (src is null || src.Points is null || src.Points.Count == 0) continue;

            var pts = new List<Vector2>(src.Points);
            float arcLen = src.ArcLength > 0f ? src.ArcLength : HumanStrokeGeometry.ComputeArcLength(pts);
            items.Add(new HumanStroke
            {
                Points = pts,
                Tier = src.Tier,
                RegionClusterId = src.RegionClusterId,
                ArcLength = arcLen,
                ImportanceScore = src.ImportanceScore,
                AllowOvershoot = src.AllowOvershoot,
                SpeedMultiplier = src.SpeedMultiplier,
                TargetLayerIndex = src.TargetLayerIndex,
                TargetBrushSize = src.TargetBrushSize,
                TargetTransparencyPct = src.TargetTransparencyPct,
                FillBrushRadiusPx = src.FillBrushRadiusPx
            });
        }

        int n = items.Count;
        if (n == 0)
            return new List<HumanStroke>();

        // 1. Compute foreground bounding hull and per-stroke geometric features
        var centroids = new Vector2[n];
        var bMins = new Vector2[n];
        var bMaxs = new Vector2[n];
        var spans = new float[n];
        var smoothness = new float[n];
        float maxArcLen = 1e-4f;
        float maxSpan = 1e-4f;

        float fgMinX = float.MaxValue, fgMinY = float.MaxValue;
        float fgMaxX = float.MinValue, fgMaxY = float.MinValue;

        for (int i = 0; i < n; i++)
        {
            var pts = items[i].Points;
            centroids[i] = HumanStrokeGeometry.ComputeCentroid(pts);
            var (bMin, bMax) = HumanStrokeGeometry.ComputeBoundingBox(pts);
            bMins[i] = bMin;
            bMaxs[i] = bMax;
            spans[i] = Vector2.Distance(bMin, bMax);
            smoothness[i] = HumanStrokeGeometry.ComputeSmoothness(pts);

            if (items[i].ArcLength > maxArcLen) maxArcLen = items[i].ArcLength;
            if (spans[i] > maxSpan) maxSpan = spans[i];

            if (bMin.X < fgMinX) fgMinX = bMin.X;
            if (bMin.Y < fgMinY) fgMinY = bMin.Y;
            if (bMax.X > fgMaxX) fgMaxX = bMax.X;
            if (bMax.Y > fgMaxY) fgMaxY = bMax.Y;
        }

        Vector2 fgCenter = new((fgMinX + fgMaxX) * 0.5f, (fgMinY + fgMaxY) * 0.5f);
        float fgHalfDiag = MathF.Max(1f, Vector2.Distance(new Vector2(fgMinX, fgMinY), new Vector2(fgMaxX, fgMaxY)) * 0.5f);

        for (int i = 0; i < n; i++)
        {
            float normLen = Math.Clamp(items[i].ArcLength / maxArcLen, 0f, 1f);
            float normSpan = Math.Clamp(spans[i] / maxSpan, 0f, 1f);
            float distFromCenter = Vector2.Distance(centroids[i], fgCenter);
            float outerHullProx = Math.Clamp(distFromCenter / fgHalfDiag, 0f, 1f);

            items[i].ImportanceScore =
                0.45f * normLen +
                0.25f * normSpan +
                0.18f * outerHullProx +
                0.12f * smoothness[i];
        }

        if (connectedFormOrder)
        {
            return ChoreographConnectedFormByForm(
                items,
                centroids,
                bMins,
                bMaxs,
                fgMinX,
                fgMinY,
                fgMaxX,
                fgMaxY,
                canvasWidth,
                canvasHeight,
                s,
                includeGesturePass,
                rand,
                manualStartAnchorPx);
        }

        // 2. Strict 3-Tier Partition:
        //    Tier 1 (MacroStructure): top ~18% (at least 1)
        //    Tier 3 (MicroDetail): shortest/lowest-importance ~30% (outside Tier 1)
        //    Tier 2 (SecondaryRegion): middle structural contours
        var rankedIndices = Enumerable.Range(0, n)
            .OrderByDescending(i => items[i].ImportanceScore)
            .ThenByDescending(i => items[i].ArcLength)
            .ToArray();

        int macroCount = Math.Max(1, (int)Math.Round(n * 0.18));
        if (macroCount > n) macroCount = n;

        int remaining = n - macroCount;
        int microCount = remaining >= 2 ? Math.Clamp((int)Math.Round(n * 0.30), 1, remaining - 1) : 0;
        if (n == 2)
        {
            macroCount = 1;
            microCount = 0;
        }
        else if (n == 3)
        {
            macroCount = 1;
            microCount = 1;
        }

        int secondaryCount = n - macroCount - microCount;

        var tier1 = new List<HumanStroke>(macroCount);
        var tier2 = new List<HumanStroke>(secondaryCount);
        var tier3 = new List<HumanStroke>(microCount);

        for (int r = 0; r < n; r++)
        {
            var st = items[rankedIndices[r]];
            if (r < macroCount)
            {
                st.Tier = StrokeTier.MacroStructure;
                st.SpeedMultiplier = 1.05;
                st.AllowOvershoot = true;
                tier1.Add(st);
            }
            else if (r < macroCount + secondaryCount)
            {
                st.Tier = StrokeTier.SecondaryRegion;
                st.SpeedMultiplier = 1.00;
                st.AllowOvershoot = true;
                tier2.Add(st);
            }
            else
            {
                st.Tier = StrokeTier.MicroDetail;
                st.SpeedMultiplier = 0.82;
                st.AllowOvershoot = false;
                tier3.Add(st);
            }
        }

        var result = new List<HumanStroke>(n + 10);
        int nextClusterId = 1;

        // 3. Optional Loose Gesture Opener (4-10 heavily simplified macro flow arcs prepended before Tier 1)
        if (includeGesturePass && tier1.Count > 0)
        {
            var gestureStrokes = SynthesizeGesturePass(tier1, items, s, rand);
            for (int i = 0; i < gestureStrokes.Count; i++)
                gestureStrokes[i].RegionClusterId = 0;
            result.AddRange(gestureStrokes);
        }

        // 4. Order Tier 1 (MacroStructure) from top/central focal stroke outward with ergonomic pull bias
        if (tier1.Count > 0)
        {
            var orderedTier1 = OrderClusterStrokes(tier1, canvasWidth, canvasHeight, s, rand, startFromFocal: true);
            for (int i = 0; i < orderedTier1.Count; i++)
                orderedTier1[i].RegionClusterId = nextClusterId;
            nextClusterId++;
            result.AddRange(orderedTier1);
        }

        // 5. Spatial Region Clustering (seeded K-Means++) for Tier 2 (SecondaryRegion)
        if (tier2.Count > 0)
        {
            var orderedTier2 = ClusterStrokesSpatially(tier2, canvasWidth, canvasHeight, s, ref nextClusterId, rand);
            result.AddRange(orderedTier2);
        }

        // 6. Spatial Region Clustering (seeded K-Means++) for Tier 3 (MicroDetail)
        if (tier3.Count > 0)
        {
            var orderedTier3 = ClusterStrokesSpatially(tier3, canvasWidth, canvasHeight, s, ref nextClusterId, rand);
            result.AddRange(orderedTier3);
        }

        return result;
    }

    private static List<HumanStroke> ChoreographConnectedFormByForm(
        List<HumanStroke> items,
        Vector2[] centroids,
        Vector2[] bMins,
        Vector2[] bMaxs,
        float fgMinX,
        float fgMinY,
        float fgMaxX,
        float fgMaxY,
        int canvasWidth,
        int canvasHeight,
        double s,
        bool includeGesturePass,
        Random rand,
        Vector2? manualStartAnchorPx = null)
    {
        int n = items.Count;
        float fgWidth = MathF.Max(1f, fgMaxX - fgMinX);
        float fgHeight = MathF.Max(1f, fgMaxY - fgMinY);
        float fgDiag = MathF.Max(1f, MathF.Sqrt(fgWidth * fgWidth + fgHeight * fgHeight));

        // Pre-sample up to 8 representative points per stroke for fast proximity & zone adjacency
        var samples = new Vector2[n][];
        for (int i = 0; i < n; i++)
            samples[i] = SampleStrokePoints(items[i].Points, maxSamples: 8);

        // Scale anatomical zone diameter proportionally to foreground dimensions so full heads/faces stay
        // intact inside Zone 1 on 600+ px canvases (~156-197 px) while small figures keep a 90 px floor.
        float minSide = MathF.Min(fgWidth, fgHeight);
        float maxSide = MathF.Max(fgWidth, fgHeight);
        float rawZone = minSide >= 240f
            ? MathF.Max(minSide * 0.30f, maxSide * 0.24f)
            : minSide * 0.30f;
        float zoneSizePx = Math.Clamp(rawZone, 90f, 240f);

        // 1. Build stroke proximity graph via Union-Find (scale-adaptive local neighborhood so interior
        // facial features inside a large head stay united with the head outline while separate figures stay apart)
        var parent = new int[n];
        for (int i = 0; i < n; i++) parent[i] = i;

        int Find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        void Union(int a, int b)
        {
            int ra = Find(a);
            int rb = Find(b);
            if (ra != rb) parent[ra] = rb;
        }

        float neighborhoodDist = Math.Clamp(zoneSizePx * 0.30f, 18f, 56f);
        float neighborhoodDistSq = neighborhoodDist * neighborhoodDist;

        for (int i = 0; i < n; i++)
        {
            Vector2 aMin = bMins[i];
            Vector2 aMax = bMaxs[i];
            var aPts = samples[i];

            for (int j = i + 1; j < n; j++)
            {
                if (Find(i) == Find(j)) continue;

                // Fast AABB rejection
                if (bMaxs[j].X < aMin.X - neighborhoodDist || bMins[j].X > aMax.X + neighborhoodDist ||
                    bMaxs[j].Y < aMin.Y - neighborhoodDist || bMins[j].Y > aMax.Y + neighborhoodDist)
                    continue;

                if (MinSampleDistanceSq(aPts, samples[j]) <= neighborhoodDistSq)
                    Union(i, j);
            }
        }

        // Group into connected components and track component arc-length mass
        var compMap = new Dictionary<int, List<int>>();
        var compTotalLen = new Dictionary<int, float>();
        for (int i = 0; i < n; i++)
        {
            int root = Find(i);
            if (!compMap.TryGetValue(root, out var list))
            {
                list = new List<int>();
                compMap[root] = list;
                compTotalLen[root] = 0f;
            }
            list.Add(i);
            compTotalLen[root] += MathF.Max(1f, items[i].ArcLength);
        }

        int largestCompRoot = -1;
        float maxCompLen = 1f;
        foreach (var kv in compTotalLen)
        {
            if (kv.Value > maxCompLen || largestCompRoot < 0)
            {
                maxCompLen = MathF.Max(1f, kv.Value);
                largestCompRoot = kv.Key;
            }
        }

        // Split huge connected masses into cohesive scale-adaptive anatomical sub-zones
        var zones = new List<List<int>>(compMap.Count * 2);
        var zoneCompIds = new List<int>(compMap.Count * 2);
        foreach (var kv in compMap)
        {
            int compRoot = kv.Key;
            var comp = kv.Value;
            float cMinX = float.MaxValue, cMinY = float.MaxValue;
            float cMaxX = float.MinValue, cMaxY = float.MinValue;
            for (int k = 0; k < comp.Count; k++)
            {
                int idx = comp[k];
                if (bMins[idx].X < cMinX) cMinX = bMins[idx].X;
                if (bMins[idx].Y < cMinY) cMinY = bMins[idx].Y;
                if (bMaxs[idx].X > cMaxX) cMaxX = bMaxs[idx].X;
                if (bMaxs[idx].Y > cMaxY) cMaxY = bMaxs[idx].Y;
            }

            float compMaxSide = MathF.Max(cMaxX - cMinX, cMaxY - cMinY);
            if (comp.Count > 24 || (comp.Count >= 4 && compMaxSide > zoneSizePx * 1.18f))
            {
                int kCount = (int)Math.Ceiling(comp.Count / 26.0);
                int kSpan = Math.Max(2, (int)Math.Ceiling(compMaxSide / (zoneSizePx * 1.05f)));
                int k = Math.Clamp(Math.Max(kCount, kSpan), 2, Math.Min(comp.Count, 12));

                var compCentroids = new Vector2[comp.Count];
                for (int i = 0; i < comp.Count; i++)
                    compCentroids[i] = centroids[comp[i]];

                int[] subAssign = RunDeterministicKMeansPlusPlus(compCentroids, k, seed: 2701 ^ (comp.Count * 37 + k * 11));
                var subLists = new List<int>[k];
                for (int c = 0; c < k; c++) subLists[c] = new List<int>();
                for (int i = 0; i < comp.Count; i++)
                    subLists[subAssign[i]].Add(comp[i]);

                for (int c = 0; c < k; c++)
                {
                    if (subLists[c].Count > 0)
                    {
                        zones.Add(subLists[c]);
                        zoneCompIds.Add(compRoot);
                    }
                }
            }
            else
            {
                zones.Add(comp);
                zoneCompIds.Add(compRoot);
            }
        }

        int zoneCount = zones.Count;
        var zoneCenters = new Vector2[zoneCount];
        var zoneSamples = new List<Vector2>[zoneCount];
        var zoneTotalLen = new float[zoneCount];
        var zoneBboxSpans = new float[zoneCount];

        for (int z = 0; z < zoneCount; z++)
        {
            var zList = zones[z];
            Vector2 cSum = Vector2.Zero;
            float lenSum = 0f;
            float zMinX = float.MaxValue, zMinY = float.MaxValue;
            float zMaxX = float.MinValue, zMaxY = float.MinValue;
            var zPts = new List<Vector2>(zList.Count * 4);
            for (int i = 0; i < zList.Count; i++)
            {
                int idx = zList[i];
                cSum += centroids[idx];
                lenSum += items[idx].ArcLength;
                if (bMins[idx].X < zMinX) zMinX = bMins[idx].X;
                if (bMins[idx].Y < zMinY) zMinY = bMins[idx].Y;
                if (bMaxs[idx].X > zMaxX) zMaxX = bMaxs[idx].X;
                if (bMaxs[idx].Y > zMaxY) zMaxY = bMaxs[idx].Y;

                var sp = samples[idx];
                int step = Math.Max(1, sp.Length / 4);
                for (int p = 0; p < sp.Length; p += step)
                    zPts.Add(sp[p]);
            }
            zoneCenters[z] = cSum / zList.Count;
            zoneTotalLen[z] = lenSum;
            zoneBboxSpans[z] = MathF.Max(1f, Vector2.Distance(new Vector2(zMinX, zMinY), new Vector2(zMaxX, zMaxY)));
            zoneSamples[z] = zPts;
        }

        // 2. Coarse 24x24 Stroke-Density & Detail Grid for Automatic Dense Focal Mass / Head-First Anchor
        const int gridN = 24;
        var inkGrid = new float[gridN, gridN];
        var mainCompInkGrid = new float[gridN, gridN];
        var detailGrid = new float[gridN, gridN];
        var cellStamp = new int[gridN, gridN];

        int ToGridX(float x) => Math.Clamp((int)((x - fgMinX) / fgWidth * (gridN - 1)), 0, gridN - 1);
        int ToGridY(float y) => Math.Clamp((int)((y - fgMinY) / fgHeight * (gridN - 1)), 0, gridN - 1);

        for (int i = 0; i < n; i++)
        {
            var pts = items[i].Points;
            if (pts.Count == 0) continue;
            bool inLargest = Find(i) == largestCompRoot;
            int stamp = i + 1;

            int gx0 = ToGridX(pts[0].X);
            int gy0 = ToGridY(pts[0].Y);
            if (pts.Count == 1)
            {
                inkGrid[gx0, gy0] += 1f;
                if (inLargest) mainCompInkGrid[gx0, gy0] += 1f;
                if (cellStamp[gx0, gy0] != stamp)
                {
                    cellStamp[gx0, gy0] = stamp;
                    detailGrid[gx0, gy0] += 2.5f;
                }
                continue;
            }

            for (int p = 0; p < pts.Count; p++)
            {
                int gx = ToGridX(pts[p].X);
                int gy = ToGridY(pts[p].Y);
                float seg = p > 0 ? Vector2.Distance(pts[p - 1], pts[p]) : 0.5f;
                inkGrid[gx, gy] += seg;
                if (inLargest) mainCompInkGrid[gx, gy] += seg;

                if (cellStamp[gx, gy] != stamp)
                {
                    cellStamp[gx, gy] = stamp;
                    detailGrid[gx, gy] += 2.5f;
                }

                if (p > 0 && p < pts.Count - 1)
                {
                    Vector2 v1 = pts[p] - pts[p - 1];
                    Vector2 v2 = pts[p + 1] - pts[p];
                    float l1 = v1.Length();
                    float l2 = v2.Length();
                    if (l1 > 1e-4f && l2 > 1e-4f)
                    {
                        float dot = Math.Clamp(Vector2.Dot(v1 / l1, v2 / l2), -1f, 1f);
                        float turn = (1f - dot) * 0.5f;
                        detailGrid[gx, gy] += turn * 1.5f;
                    }
                }
            }
        }

        var smoothInk = SmoothGrid3x3(inkGrid, gridN);
        var smoothMainInk = SmoothGrid3x3(mainCompInkGrid, gridN);
        var smoothDetail = SmoothGrid3x3(detailGrid, gridN);

        // Compute weighted center of mass & vertical spread from the largest connected figure's smoothed ink
        double sumW = 0.0, sumWX = 0.0, sumWY = 0.0;
        for (int gy = 0; gy < gridN; gy++)
        for (int gx = 0; gx < gridN; gx++)
        {
            float w = smoothMainInk[gx, gy];
            if (w <= 1e-5f) continue;
            float cx = fgMinX + (gx + 0.5f) / gridN * fgWidth;
            float cy = fgMinY + (gy + 0.5f) / gridN * fgHeight;
            sumW += w;
            sumWX += w * cx;
            sumWY += w * cy;
        }

        float massCenterX = sumW > 1e-5 ? (float)(sumWX / sumW) : (fgMinX + fgMaxX) * 0.5f;
        float massCenterY = sumW > 1e-5 ? (float)(sumWY / sumW) : (fgMinY + fgMaxY) * 0.5f;

        double sumVarY = 0.0;
        if (sumW > 1e-5)
        {
            for (int gy = 0; gy < gridN; gy++)
            for (int gx = 0; gx < gridN; gx++)
            {
                float w = smoothMainInk[gx, gy];
                if (w <= 1e-5f) continue;
                float cy = fgMinY + (gy + 0.5f) / gridN * fgHeight;
                double dy = cy - massCenterY;
                sumVarY += w * dy * dy;
            }
        }
        float massStdY = sumW > 1e-5 ? MathF.Sqrt((float)(sumVarY / sumW)) : fgHeight * 0.25f;
        Vector2 massCenter = new(massCenterX, massCenterY);
        Vector2 headTarget = new(massCenterX, massCenterY - 0.22f * MathF.Max(fgHeight * 0.12f, massStdY));

        int firstZone = 0;
        Vector2 focalTarget;

        if (manualStartAnchorPx.HasValue)
        {
            // Explicit user 1-click Start Point Pin: strictly select the closest zone to the pinned point
            Vector2 pin = manualStartAnchorPx.Value;
            var pinCloud = new List<Vector2>(1) { pin };
            float bestPinDistSq = float.MaxValue;
            float bestCenterDistSq = float.MaxValue;
            for (int z = 0; z < zoneCount; z++)
            {
                float dSq = MinCloudDistanceSq(pinCloud, zoneSamples[z]);
                float cSq = Vector2.DistanceSquared(pin, zoneCenters[z]);
                if (dSq < bestPinDistSq - 0.5f || (MathF.Abs(dSq - bestPinDistSq) <= 0.5f && cSq < bestCenterDistSq))
                {
                    bestPinDistSq = dSq;
                    bestCenterDistSq = cSq;
                    firstZone = z;
                }
            }
            focalTarget = pin;
        }
        else
        {
            // Automatic Dense Focal Mass / Head-First Anchor scoring
            var zoneInk = new float[zoneCount];
            var zoneDetail = new float[zoneCount];
            var zoneCompact = new float[zoneCount];
            float maxZoneInk = 1e-4f, maxZoneDetail = 1e-4f, maxZoneCompact = 1e-4f;

            for (int z = 0; z < zoneCount; z++)
            {
                var zList = zones[z];
                float inkAcc = smoothInk[ToGridX(zoneCenters[z].X), ToGridY(zoneCenters[z].Y)];
                float detAcc = smoothDetail[ToGridX(zoneCenters[z].X), ToGridY(zoneCenters[z].Y)];
                for (int i = 0; i < zList.Count; i++)
                {
                    Vector2 c = centroids[zList[i]];
                    int gx = ToGridX(c.X);
                    int gy = ToGridY(c.Y);
                    inkAcc += smoothInk[gx, gy];
                    detAcc += smoothDetail[gx, gy];
                }
                float denom = zList.Count + 1f;
                zoneInk[z] = inkAcc / denom;
                zoneDetail[z] = detAcc / denom;
                zoneCompact[z] = zList.Count >= 2 ? (zList.Count / MathF.Max(24f, zoneBboxSpans[z])) : 0f;

                if (zoneInk[z] > maxZoneInk) maxZoneInk = zoneInk[z];
                if (zoneDetail[z] > maxZoneDetail) maxZoneDetail = zoneDetail[z];
                if (zoneCompact[z] > maxZoneCompact) maxZoneCompact = zoneCompact[z];
            }

            float bestAnchorScore = float.MinValue;
            for (int z = 0; z < zoneCount; z++)
            {
                float normInk = zoneInk[z] / maxZoneInk;
                float normDetail = zoneDetail[z] / maxZoneDetail;
                float normCompact = zoneCompact[z] / maxZoneCompact;
                float distToHead = Vector2.Distance(zoneCenters[z], headTarget) / fgDiag;
                float headProx = MathF.Exp(-distToHead * distToHead * 4.5f);
                float compBonus = compTotalLen[zoneCompIds[z]] / maxCompLen;

                float score =
                    0.34f * normDetail +
                    0.22f * normInk +
                    0.16f * normCompact +
                    0.28f * headProx +
                    0.22f * compBonus;

                if (score > bestAnchorScore)
                {
                    bestAnchorScore = score;
                    firstZone = z;
                }
            }
            focalTarget = zoneCenters[firstZone];
        }

        // Keep an intact head/face contour united with all of its interior/rim features inside Zone 1:
        // if firstZone's longest outer contour fits within a single zone bbox, absorb strokes of the
        // same connected component whose centroids fall inside that outer contour's bounding box.
        if (zoneCount > 1 && zones[firstZone].Count > 0)
        {
            var fz = zones[firstZone];
            int anchorIdx = fz[0];
            float bestAnchorLen = items[anchorIdx].ArcLength;
            for (int i = 1; i < fz.Count; i++)
            {
                int cand = fz[i];
                if (items[cand].ArcLength > bestAnchorLen)
                {
                    bestAnchorLen = items[cand].ArcLength;
                    anchorIdx = cand;
                }
            }

            float bw = bMaxs[anchorIdx].X - bMins[anchorIdx].X;
            float bh = bMaxs[anchorIdx].Y - bMins[anchorIdx].Y;
            float anchorMaxSide = MathF.Max(bw, bh);
            float maxAbsorbSide = zoneSizePx * 1.15f;

            if (anchorMaxSide >= 24f && anchorMaxSide <= maxAbsorbSide)
            {
                Vector2 boxMin = new(bMins[anchorIdx].X - 4f, bMins[anchorIdx].Y - 4f);
                Vector2 boxMax = new(bMaxs[anchorIdx].X + 4f, bMaxs[anchorIdx].Y + 4f);
                int firstComp = zoneCompIds[firstZone];

                for (int z = 0; z < zoneCount; z++)
                {
                    if (z == firstZone || zoneCompIds[z] != firstComp) continue;
                    var other = zones[z];
                    for (int i = other.Count - 1; i >= 0; i--)
                    {
                        int sIdx = other[i];
                        Vector2 c = centroids[sIdx];
                        float sbMax = MathF.Max(bMaxs[sIdx].X - bMins[sIdx].X, bMaxs[sIdx].Y - bMins[sIdx].Y);
                        if (sbMax <= maxAbsorbSide &&
                            c.X >= boxMin.X && c.X <= boxMax.X &&
                            c.Y >= boxMin.Y && c.Y <= boxMax.Y)
                        {
                            other.RemoveAt(i);
                            fz.Add(sIdx);
                            var sp = samples[sIdx];
                            int stp = Math.Max(1, sp.Length / 4);
                            for (int p = 0; p < sp.Length; p += stp)
                                zoneSamples[firstZone].Add(sp[p]);
                        }
                    }
                }
            }
        }

        // 3. Connected Outward Growth: always advance to the unvisited zone closest to already-drawn strokes
        var zoneUsed = new bool[zoneCount];
        for (int z = 0; z < zoneCount; z++)
        {
            if (zones[z].Count == 0)
                zoneUsed[z] = true;
        }
        var zoneOrder = new List<int>(zoneCount) { firstZone };
        zoneUsed[firstZone] = true;

        var drawnCloud = new List<Vector2>(n * 3);
        drawnCloud.AddRange(zoneSamples[firstZone]);

        for (int step = 1; step < zoneCount; step++)
        {
            int bestZ = -1;
            float bestScore = float.MaxValue;

            for (int z = 0; z < zoneCount; z++)
            {
                if (zoneUsed[z]) continue;

                float minDistSq = MinCloudDistanceSq(zoneSamples[z], drawnCloud);
                float minDist = MathF.Sqrt(minDistSq);
                // Slight upper-to-lower tie-breaker when two adjacent zones are equidistant
                float score = minDist + (zoneCenters[z].Y - fgMinY) * 0.04f;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestZ = z;
                }
            }

            if (bestZ < 0) break;
            zoneUsed[bestZ] = true;
            zoneOrder.Add(bestZ);
            drawnCloud.AddRange(zoneSamples[bestZ]);
        }

        var result = new List<HumanStroke>(n + 4);

        // 5. Line-of-Action + Head-Zone Cohesive Gesture Opener (never drops random bottom twigs)
        if (includeGesturePass)
        {
            var gestureStrokes = SynthesizeCohesiveGesturePass(
                items,
                zones,
                zoneCompIds,
                firstZone,
                massCenter,
                s,
                rand);
            for (int i = 0; i < gestureStrokes.Count; i++)
                gestureStrokes[i].RegionClusterId = 0;
            result.AddRange(gestureStrokes);
        }

        // 4. Local Outer-Shape-First (Long Structural Contours -> Medium Features -> Tiny Accents) Inside Each Zone
        float macroMinLen = MathF.Max(22f, zoneSizePx * 0.14f);
        const float mediumMinLen = 8.0f;
        int nextClusterId = 1;
        Vector2? prevCursor = null;

        for (int oi = 0; oi < zoneOrder.Count; oi++)
        {
            int zIdx = zoneOrder[oi];
            var zIndices = zones[zIdx];
            int zCount = zIndices.Count;
            if (zCount == 0) continue;

            // Rank strokes locally within this zone by ArcLength first so full outer silhouettes appear immediately
            var localRanked = zIndices
                .OrderByDescending(idx => items[idx].ArcLength)
                .ThenByDescending(idx => items[idx].ImportanceScore)
                .ToArray();

            var localMacro = new List<HumanStroke>();
            var localSecondary = new List<HumanStroke>();
            var localMicro = new List<HumanStroke>();

            for (int r = 0; r < zCount; r++)
            {
                var st = items[localRanked[r]];
                if (st.ArcLength >= macroMinLen)
                {
                    st.Tier = StrokeTier.MacroStructure;
                    st.SpeedMultiplier = 1.05;
                    st.AllowOvershoot = true;
                    localMacro.Add(st);
                }
                else if (st.ArcLength >= mediumMinLen)
                {
                    st.Tier = StrokeTier.SecondaryRegion;
                    st.SpeedMultiplier = 1.00;
                    st.AllowOvershoot = true;
                    localSecondary.Add(st);
                }
                else
                {
                    st.Tier = StrokeTier.MicroDetail;
                    st.SpeedMultiplier = 0.82;
                    st.AllowOvershoot = false;
                    localMicro.Add(st);
                }
            }

            // If no stroke in a small zone reaches macroMinLen, promote the top 25% longest strokes so it still leads with structure
            if (localMacro.Count == 0 && zCount > 0)
            {
                int promote = Math.Max(1, (int)Math.Round(zCount * 0.25));
                localSecondary.Clear();
                localMicro.Clear();
                for (int r = 0; r < zCount; r++)
                {
                    var st = items[localRanked[r]];
                    if (r < promote)
                    {
                        st.Tier = StrokeTier.MacroStructure;
                        st.SpeedMultiplier = 1.05;
                        st.AllowOvershoot = true;
                        localMacro.Add(st);
                    }
                    else if (st.ArcLength >= mediumMinLen)
                    {
                        st.Tier = StrokeTier.SecondaryRegion;
                        st.SpeedMultiplier = 1.00;
                        st.AllowOvershoot = true;
                        localSecondary.Add(st);
                    }
                    else
                    {
                        st.Tier = StrokeTier.MicroDetail;
                        st.SpeedMultiplier = 0.82;
                        st.AllowOvershoot = false;
                        localMicro.Add(st);
                    }
                }
            }

            int cid = nextClusterId++;

            // Order local Macro (longest outer contour first -> touching neighbors) -> Secondary -> Micro contiguously
            if (localMacro.Count > 0)
            {
                var orderedMacro = OrderClusterStrokes(
                    localMacro,
                    canvasWidth,
                    canvasHeight,
                    s,
                    rand,
                    startFromFocal: prevCursor is null,
                    previousCursor: prevCursor,
                    focalAnchor: focalTarget,
                    startLongestFirst: true);

                for (int i = 0; i < orderedMacro.Count; i++)
                    orderedMacro[i].RegionClusterId = cid;

                result.AddRange(orderedMacro);
                prevCursor = orderedMacro[^1].Points[^1];
            }

            if (localSecondary.Count > 0)
            {
                var orderedSec = OrderClusterStrokes(
                    localSecondary,
                    canvasWidth,
                    canvasHeight,
                    s,
                    rand,
                    startFromFocal: false,
                    previousCursor: prevCursor,
                    focalAnchor: focalTarget);

                for (int i = 0; i < orderedSec.Count; i++)
                    orderedSec[i].RegionClusterId = cid;

                result.AddRange(orderedSec);
                prevCursor = orderedSec[^1].Points[^1];
            }

            if (localMicro.Count > 0)
            {
                var orderedMicro = OrderClusterStrokes(
                    localMicro,
                    canvasWidth,
                    canvasHeight,
                    s,
                    rand,
                    startFromFocal: false,
                    previousCursor: prevCursor,
                    focalAnchor: focalTarget);

                for (int i = 0; i < orderedMicro.Count; i++)
                    orderedMicro[i].RegionClusterId = cid;

                result.AddRange(orderedMicro);
                prevCursor = orderedMicro[^1].Points[^1];
            }
        }

        return result;
    }

    private static float[,] SmoothGrid3x3(float[,] src, int size)
    {
        var dst = new float[size, size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float sum = 0f;
            float wSum = 0f;
            for (int dy = -1; dy <= 1; dy++)
            {
                int ny = y + dy;
                if (ny < 0 || ny >= size) continue;
                int wy = dy == 0 ? 2 : 1;
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx;
                    if (nx < 0 || nx >= size) continue;
                    int w = wy * (dx == 0 ? 2 : 1);
                    sum += src[nx, ny] * w;
                    wSum += w;
                }
            }
            dst[x, y] = wSum > 0f ? sum / wSum : src[x, y];
        }
        return dst;
    }

    private static List<HumanStroke> SynthesizeCohesiveGesturePass(
        List<HumanStroke> items,
        List<List<int>> zones,
        List<int> zoneCompIds,
        int firstZone,
        Vector2 massCenter,
        double strength,
        Random rand)
    {
        var gestures = new List<HumanStroke>(3);
        if (zones.Count == 0 || firstZone < 0 || firstZone >= zones.Count)
            return gestures;

        int mainCompId = zoneCompIds[firstZone];
        int? targetLayer = null;

        // 1. Faint Head/Focal-Zone anchor arc (longest structural curve inside firstZone)
        int bestHeadStrokeIdx = -1;
        float bestHeadLen = -1f;
        var headZone = zones[firstZone];
        for (int i = 0; i < headZone.Count; i++)
        {
            int idx = headZone[i];
            if (items[idx].Points.Count >= 2 && items[idx].ArcLength > bestHeadLen)
            {
                bestHeadLen = items[idx].ArcLength;
                bestHeadStrokeIdx = idx;
            }
        }

        if (bestHeadStrokeIdx >= 0)
        {
            var headSrc = items[bestHeadStrokeIdx];
            targetLayer = headSrc.TargetLayerIndex;
            float eps = Math.Clamp(headSrc.ArcLength * 0.08f, 3.5f, 12.0f);
            var simp = CsiCurveFitter.RamerDouglasPeucker(headSrc.Points, eps);
            if (simp.Count >= 2)
            {
                var smooth = CsiCurveFitter.FitCentripetalCatmullRom(simp, uniformStepPx: 3.5f);
                var loose = CsiCurveFitter.ApplyTierHandDrift(smooth, StrokeTier.Gesture, Math.Max(0.35, strength), jitterScale: 1.0, rng: rand, highFidelity: false);
                gestures.Add(new HumanStroke
                {
                    Points = loose,
                    Tier = StrokeTier.Gesture,
                    RegionClusterId = 0,
                    ArcLength = HumanStrokeGeometry.ComputeArcLength(loose),
                    ImportanceScore = headSrc.ImportanceScore,
                    AllowOvershoot = true,
                    SpeedMultiplier = 1.35,
                    TargetLayerIndex = targetLayer
                });
            }
        }

        // 2. Sweeping Line-of-Action spine curve through the main connected mass (2D PCA principal axis + 6 longitudinal bins)
        var mainPts = new List<Vector2>();
        for (int z = 0; z < zones.Count; z++)
        {
            if (zoneCompIds[z] != mainCompId) continue;
            var zList = zones[z];
            for (int i = 0; i < zList.Count; i++)
            {
                var pts = items[zList[i]].Points;
                int step = Math.Max(1, pts.Count / 12);
                for (int p = 0; p < pts.Count; p += step)
                    mainPts.Add(pts[p]);
                if (pts.Count > 1)
                    mainPts.Add(pts[^1]);
            }
        }

        if (mainPts.Count >= 6)
        {
            double sxx = 0.0, syy = 0.0, sxy = 0.0;
            for (int i = 0; i < mainPts.Count; i++)
            {
                double dx = mainPts[i].X - massCenter.X;
                double dy = mainPts[i].Y - massCenter.Y;
                sxx += dx * dx;
                syy += dy * dy;
                sxy += dx * dy;
            }

            double majorAngle = 0.5 * Math.Atan2(2.0 * sxy, sxx - syy);
            Vector2 majorDir = new((float)Math.Cos(majorAngle), (float)Math.Sin(majorAngle));
            // Orient Line-of-Action top-to-bottom (or left-to-right if nearly horizontal)
            if (majorDir.Y < -0.05f || (MathF.Abs(majorDir.Y) <= 0.05f && majorDir.X < 0f))
                majorDir = -majorDir;

            float minProj = float.MaxValue, maxProj = float.MinValue;
            for (int i = 0; i < mainPts.Count; i++)
            {
                float proj = Vector2.Dot(mainPts[i] - massCenter, majorDir);
                if (proj < minProj) minProj = proj;
                if (proj > maxProj) maxProj = proj;
            }

            float projSpan = maxProj - minProj;
            if (projSpan >= 24f)
            {
                const int binCount = 6;
                var binSum = new Vector2[binCount];
                var binCountArr = new int[binCount];
                for (int i = 0; i < mainPts.Count; i++)
                {
                    float proj = Vector2.Dot(mainPts[i] - massCenter, majorDir);
                    int b = Math.Clamp((int)((proj - minProj) / projSpan * binCount), 0, binCount - 1);
                    binSum[b] += mainPts[i];
                    binCountArr[b]++;
                }

                var spineKnots = new List<Vector2>(binCount);
                for (int b = 0; b < binCount; b++)
                {
                    if (binCountArr[b] > 0)
                        spineKnots.Add(binSum[b] / binCountArr[b]);
                }

                if (spineKnots.Count >= 2)
                {
                    var smoothSpine = CsiCurveFitter.FitCentripetalCatmullRom(spineKnots, uniformStepPx: 3.5f);
                    var looseSpine = CsiCurveFitter.ApplyTierHandDrift(smoothSpine, StrokeTier.Gesture, Math.Max(0.4, strength), jitterScale: 1.0, rng: rand, highFidelity: false);
                    gestures.Add(new HumanStroke
                    {
                        Points = looseSpine,
                        Tier = StrokeTier.Gesture,
                        RegionClusterId = 0,
                        ArcLength = HumanStrokeGeometry.ComputeArcLength(looseSpine),
                        ImportanceScore = 1.0f,
                        AllowOvershoot = true,
                        SpeedMultiplier = 1.40,
                        TargetLayerIndex = targetLayer
                    });
                }
            }
        }

        return gestures;
    }

    private static Vector2[] SampleStrokePoints(List<Vector2> pts, int maxSamples)
    {
        if (pts.Count <= maxSamples)
            return pts.ToArray();

        var result = new Vector2[maxSamples];
        for (int i = 0; i < maxSamples; i++)
        {
            int idx = (int)Math.Round(i * (pts.Count - 1) / (double)(maxSamples - 1));
            result[i] = pts[idx];
        }
        return result;
    }

    private static float MinSampleDistanceSq(Vector2[] a, Vector2[] b)
    {
        float best = float.MaxValue;
        for (int i = 0; i < a.Length; i++)
        {
            Vector2 pa = a[i];
            for (int j = 0; j < b.Length; j++)
            {
                float d = Vector2.DistanceSquared(pa, b[j]);
                if (d < best) best = d;
            }
        }
        return best;
    }

    private static float MinCloudDistanceSq(List<Vector2> a, List<Vector2> b)
    {
        float best = float.MaxValue;
        for (int i = 0; i < a.Count; i++)
        {
            Vector2 pa = a[i];
            for (int j = 0; j < b.Count; j++)
            {
                float d = Vector2.DistanceSquared(pa, b[j]);
                if (d < best) best = d;
            }
        }
        return best;
    }

    public static List<HumanStroke> ClusterStrokesSpatially(
        IReadOnlyList<HumanStroke> strokes,
        int canvasWidth,
        int canvasHeight,
        double humanizeStrength,
        ref int nextClusterId,
        Random? rng = null)
    {
        if (strokes is null || strokes.Count == 0)
            return new List<HumanStroke>();

        var rand = rng ?? Random.Shared;
        int count = strokes.Count;

        if (count < 4)
        {
            var single = OrderClusterStrokes(strokes, canvasWidth, canvasHeight, humanizeStrength, rand, startFromFocal: true);
            int cid = nextClusterId++;
            for (int i = 0; i < single.Count; i++)
                single[i].RegionClusterId = cid;
            return single;
        }

        int k = Math.Clamp(count / 14, 2, 10);
        if (k > count) k = count;

        var centroids = new Vector2[count];
        for (int i = 0; i < count; i++)
            centroids[i] = HumanStrokeGeometry.ComputeCentroid(strokes[i].Points);

        // Deterministic seeded K-Means++ so region partitions are reproducible and balanced
        int[] assignments = RunDeterministicKMeansPlusPlus(centroids, k, seed: 1337 ^ (count * 31 + k * 7));

        var clusters = new List<List<HumanStroke>>(k);
        var clusterCenters = new List<Vector2>(k);
        for (int c = 0; c < k; c++)
            clusters.Add(new List<HumanStroke>());

        for (int i = 0; i < count; i++)
            clusters[assignments[i]].Add(strokes[i]);

        // Drop empty clusters and compute true centroids
        var nonEmpty = new List<(List<HumanStroke> Strokes, Vector2 Center)>(k);
        for (int c = 0; c < k; c++)
        {
            if (clusters[c].Count == 0) continue;
            Vector2 sum = Vector2.Zero;
            for (int i = 0; i < clusters[c].Count; i++)
                sum += HumanStrokeGeometry.ComputeCentroid(clusters[c][i].Points);
            nonEmpty.Add((clusters[c], sum / clusters[c].Count));
        }

        // Order clusters: upper-central focal cluster first, then nearest-neighbor cluster walk
        int m = nonEmpty.Count;
        float focalX = Math.Max(1, canvasWidth) * 0.5f;
        float focalY = Math.Max(1, canvasHeight) * 0.25f;

        int firstCluster = 0;
        float bestFocalScore = float.MaxValue;
        for (int c = 0; c < m; c++)
        {
            Vector2 ctr = nonEmpty[c].Center;
            float score = ctr.Y * 0.70f + MathF.Abs(ctr.X - focalX) * 0.45f + MathF.Abs(ctr.Y - focalY) * 0.20f;
            if (score < bestFocalScore)
            {
                bestFocalScore = score;
                firstCluster = c;
            }
        }

        var clusterUsed = new bool[m];
        var clusterOrder = new List<int>(m) { firstCluster };
        clusterUsed[firstCluster] = true;
        Vector2 curClusterCenter = nonEmpty[firstCluster].Center;

        for (int step = 1; step < m; step++)
        {
            int bestC = -1;
            float bestDistSq = float.MaxValue;
            for (int c = 0; c < m; c++)
            {
                if (clusterUsed[c]) continue;
                float dSq = Vector2.DistanceSquared(curClusterCenter, nonEmpty[c].Center);
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestC = c;
                }
            }
            if (bestC < 0) break;
            clusterUsed[bestC] = true;
            clusterOrder.Add(bestC);
            curClusterCenter = nonEmpty[bestC].Center;
        }

        var ordered = new List<HumanStroke>(count);
        Vector2? prevEnd = null;

        for (int oi = 0; oi < clusterOrder.Count; oi++)
        {
            var group = nonEmpty[clusterOrder[oi]].Strokes;
            var groupOrdered = OrderClusterStrokes(
                group,
                canvasWidth,
                canvasHeight,
                humanizeStrength,
                rand,
                startFromFocal: prevEnd is null,
                previousCursor: prevEnd);

            int cid = nextClusterId++;
            for (int i = 0; i < groupOrdered.Count; i++)
                groupOrdered[i].RegionClusterId = cid;

            ordered.AddRange(groupOrdered);
            if (groupOrdered.Count > 0 && groupOrdered[^1].Points.Count > 0)
                prevEnd = groupOrdered[^1].Points[^1];
        }

        return ordered;
    }

    private static List<HumanStroke> SynthesizeGesturePass(
        List<HumanStroke> macroStrokes,
        List<HumanStroke> allStrokes,
        double strength,
        Random rand)
    {
        var candidates = macroStrokes
            .OrderByDescending(st => st.ArcLength)
            .ToList();

        if (candidates.Count < 4)
        {
            candidates = allStrokes
                .OrderByDescending(st => st.ArcLength)
                .Take(Math.Min(10, allStrokes.Count))
                .ToList();
        }

        int targetCount = Math.Clamp(candidates.Count, Math.Min(4, candidates.Count), 10);
        var gestureList = new List<HumanStroke>(targetCount);

        for (int i = 0; i < targetCount; i++)
        {
            var src = candidates[i];
            if (src.Points.Count < 2) continue;

            float eps = Math.Clamp(src.ArcLength * 0.06f, 6.0f, 16.0f);
            var simplified = CsiCurveFitter.RamerDouglasPeucker(src.Points, eps);
            if (simplified.Count < 2) continue;

            var smooth = CsiCurveFitter.FitCentripetalCatmullRom(simplified, uniformStepPx: 3.5f);
            var loose = CsiCurveFitter.ApplyTierHandDrift(smooth, StrokeTier.Gesture, Math.Max(0.4, strength), jitterScale: 1.0, rng: rand);
            if (ShouldReverseForErgonomicPull(loose, strength, rand))
                loose.Reverse();

            gestureList.Add(new HumanStroke
            {
                Points = loose,
                Tier = StrokeTier.Gesture,
                RegionClusterId = 0,
                ArcLength = HumanStrokeGeometry.ComputeArcLength(loose),
                ImportanceScore = src.ImportanceScore,
                AllowOvershoot = true,
                SpeedMultiplier = 1.35,
                TargetLayerIndex = src.TargetLayerIndex
            });
        }

        return gestureList;
    }

    private static List<HumanStroke> OrderClusterStrokes(
        IReadOnlyList<HumanStroke> group,
        int canvasWidth,
        int canvasHeight,
        double strength,
        Random rand,
        bool startFromFocal,
        Vector2? previousCursor = null,
        Vector2? focalAnchor = null,
        bool startLongestFirst = false)
    {
        int n = group.Count;
        if (n == 0)
            return new List<HumanStroke>();

        var list = new List<HumanStroke>(group);
        if (n == 1)
        {
            if (previousCursor.HasValue && list[0].Points.Count >= 2)
            {
                float d0 = Vector2.Distance(previousCursor.Value, list[0].Points[0]);
                float d1 = Vector2.Distance(previousCursor.Value, list[0].Points[^1]);
                if (MathF.Min(d0, d1) <= 12f)
                {
                    if (d1 < d0) list[0].Points.Reverse();
                    return list;
                }
            }
            if (ShouldReverseForErgonomicPull(list[0].Points, strength, rand))
                list[0].Points.Reverse();
            return list;
        }

        // Choose starting stroke
        int firstIdx = 0;
        if (startLongestFirst)
        {
            // For outer structural contours: chain directly if touching previousCursor (<= 14 px),
            // otherwise always launch with the longest outer structural contour in this zone.
            bool chainedFromCursor = false;
            if (previousCursor.HasValue)
            {
                Vector2 cur = previousCursor.Value;
                float bestD = 14f * 14f;
                for (int i = 0; i < n; i++)
                {
                    float d0 = Vector2.DistanceSquared(cur, list[i].Points[0]);
                    float d1 = Vector2.DistanceSquared(cur, list[i].Points[^1]);
                    float d = MathF.Min(d0, d1);
                    if (d <= bestD)
                    {
                        bestD = d;
                        firstIdx = i;
                        chainedFromCursor = true;
                    }
                }
            }

            if (!chainedFromCursor)
            {
                if (startFromFocal && focalAnchor.HasValue)
                {
                    Vector2 anchor = focalAnchor.Value;
                    float bestScore = float.MinValue;
                    for (int i = 0; i < n; i++)
                    {
                        Vector2 ctr = HumanStrokeGeometry.ComputeCentroid(list[i].Points);
                        float score = list[i].ArcLength - 1.25f * Vector2.Distance(ctr, anchor) + list[i].ImportanceScore * 15f;
                        if (score > bestScore)
                        {
                            bestScore = score;
                            firstIdx = i;
                        }
                    }
                }
                else
                {
                    float bestLen = -1f;
                    float bestImp = -1f;
                    for (int i = 0; i < n; i++)
                    {
                        if (list[i].ArcLength > bestLen + 0.5f ||
                            (MathF.Abs(list[i].ArcLength - bestLen) <= 0.5f && list[i].ImportanceScore > bestImp))
                        {
                            bestLen = list[i].ArcLength;
                            bestImp = list[i].ImportanceScore;
                            firstIdx = i;
                        }
                    }
                }
            }
        }
        else if (previousCursor.HasValue)
        {
            Vector2 cur = previousCursor.Value;
            float bestD = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                float d0 = Vector2.DistanceSquared(cur, list[i].Points[0]);
                float d1 = Vector2.DistanceSquared(cur, list[i].Points[^1]);
                float d = MathF.Min(d0, d1);
                if (d < bestD)
                {
                    bestD = d;
                    firstIdx = i;
                }
            }
        }
        else if (startFromFocal)
        {
            float focalX = focalAnchor?.X ?? (Math.Max(1, canvasWidth) * 0.5f);
            float focalY = focalAnchor?.Y ?? (Math.Max(1, canvasHeight) * 0.22f);
            float bestScore = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                Vector2 ctr = HumanStrokeGeometry.ComputeCentroid(list[i].Points);
                float score = MathF.Abs(ctr.Y - focalY) * 0.65f + MathF.Abs(ctr.X - focalX) * 0.35f - list[i].ImportanceScore * 40f;
                if (score < bestScore)
                {
                    bestScore = score;
                    firstIdx = i;
                }
            }
        }

        var used = new bool[n];
        used[firstIdx] = true;
        var first = list[firstIdx];
        if (previousCursor.HasValue && first.Points.Count >= 2)
        {
            float d0 = Vector2.Distance(previousCursor.Value, first.Points[0]);
            float d1 = Vector2.Distance(previousCursor.Value, first.Points[^1]);
            if (MathF.Min(d0, d1) <= 12f)
            {
                if (d1 < d0) first.Points.Reverse();
            }
            else if (ShouldReverseForErgonomicPull(first.Points, strength, rand))
            {
                first.Points.Reverse();
            }
        }
        else if (ShouldReverseForErgonomicPull(first.Points, strength, rand))
        {
            first.Points.Reverse();
        }

        var ordered = new List<HumanStroke>(n) { first };
        Vector2 curEnd = first.Points[^1];

        for (int step = 1; step < n; step++)
        {
            int idx0 = -1, idx1 = -1, idx2 = -1;
            float d0 = float.MaxValue, d1 = float.MaxValue, d2 = float.MaxValue;

            for (int i = 0; i < n; i++)
            {
                if (used[i]) continue;
                var pts = list[i].Points;
                float dist = MathF.Min(
                    Vector2.Distance(curEnd, pts[0]),
                    Vector2.Distance(curEnd, pts[^1]));

                if (dist < d0)
                {
                    idx2 = idx1; d2 = d1;
                    idx1 = idx0; d1 = d0;
                    idx0 = i; d0 = dist;
                }
                else if (dist < d1)
                {
                    idx2 = idx1; d2 = d1;
                    idx1 = i; d1 = dist;
                }
                else if (dist < d2)
                {
                    idx2 = i; d2 = dist;
                }
            }

            if (idx0 < 0) break;

            float maxLocal = MathF.Max(36f, d0 * 2.2f);
            int candCount = 1;
            if (!(startLongestFirst && d0 <= 18f))
            {
                if (idx1 >= 0 && d1 <= maxLocal) candCount = 2;
                if (candCount == 2 && idx2 >= 0 && d2 <= maxLocal) candCount = 3;
            }

            int slot = PickWeightedSlot(candCount, strength, rand);
            int chosenIdx = slot == 0 ? idx0 : (slot == 1 ? idx1 : idx2);

            used[chosenIdx] = true;
            var chosen = list[chosenIdx];

            // Prefer continuous endpoint chaining when the next stroke starts <= 12 px from current pen position,
            // otherwise apply right-handed ergonomic pull bias (top-to-bottom, left-to-right).
            float distStart = Vector2.Distance(curEnd, chosen.Points[0]);
            float distEnd = Vector2.Distance(curEnd, chosen.Points[^1]);
            bool reverse;
            if (MathF.Min(distStart, distEnd) <= 12f)
            {
                reverse = distEnd < distStart;
            }
            else
            {
                reverse = ShouldReverseForErgonomicPull(chosen.Points, strength, rand);
            }

            if (reverse)
                chosen.Points.Reverse();

            ordered.Add(chosen);
            curEnd = chosen.Points[^1];
        }

        return ordered;
    }

    private static bool ShouldReverseForErgonomicPull(IReadOnlyList<Vector2> pts, double strength, Random rand)
    {
        if (pts.Count < 2) return false;
        Vector2 span = pts[^1] - pts[0];
        if (span.LengthSquared() < 9f)
            return rand.NextDouble() < 0.20;

        // Right-handed ergonomic pull prefers top-to-bottom (+Y) and left-to-right (+X)
        float ergScore = span.Y * 0.65f + span.X * 0.35f;
        bool forwardIsErgonomic = ergScore >= 0f;
        double followProb = 0.78 + 0.12 * strength;
        return forwardIsErgonomic
            ? rand.NextDouble() > followProb
            : rand.NextDouble() < followProb;
    }

    private static int PickWeightedSlot(int count, double strength, Random rand)
    {
        if (count <= 1) return 0;

        double w0 = 0.68 - 0.16 * strength;
        double w1 = 0.22 + 0.10 * strength;
        double w2 = count >= 3 ? (0.10 + 0.06 * strength) : 0.0;
        double roll = rand.NextDouble() * (w0 + w1 + w2);

        if (roll < w0) return 0;
        if (roll < w0 + w1 || count < 3) return 1;
        return 2;
    }

    private static int[] RunDeterministicKMeansPlusPlus(Vector2[] points, int k, int seed)
    {
        int n = points.Length;
        var assignments = new int[n];
        if (k <= 1 || n <= 1)
            return assignments;

        var rng = new Random(seed);
        var centers = new Vector2[k];

        // K-Means++ initialization
        centers[0] = points[rng.Next(n)];
        var minDistSq = new double[n];

        for (int c = 1; c < k; c++)
        {
            double totalDistSq = 0.0;
            for (int i = 0; i < n; i++)
            {
                float best = float.MaxValue;
                for (int prev = 0; prev < c; prev++)
                {
                    float d = Vector2.DistanceSquared(points[i], centers[prev]);
                    if (d < best) best = d;
                }
                minDistSq[i] = best;
                totalDistSq += best;
            }

            if (totalDistSq <= 1e-6)
            {
                centers[c] = points[c % n];
                continue;
            }

            double target = rng.NextDouble() * totalDistSq;
            double acc = 0.0;
            int chosen = n - 1;
            for (int i = 0; i < n; i++)
            {
                acc += minDistSq[i];
                if (acc >= target)
                {
                    chosen = i;
                    break;
                }
            }
            centers[c] = points[chosen];
        }

        // Lloyd iterations
        var sumX = new double[k];
        var sumY = new double[k];
        var counts = new int[k];

        for (int iter = 0; iter < 18; iter++)
        {
            bool changed = false;
            Array.Clear(sumX, 0, k);
            Array.Clear(sumY, 0, k);
            Array.Clear(counts, 0, k);

            for (int i = 0; i < n; i++)
            {
                int bestC = 0;
                float bestD = Vector2.DistanceSquared(points[i], centers[0]);
                for (int c = 1; c < k; c++)
                {
                    float d = Vector2.DistanceSquared(points[i], centers[c]);
                    if (d < bestD)
                    {
                        bestD = d;
                        bestC = c;
                    }
                }

                if (assignments[i] != bestC)
                {
                    assignments[i] = bestC;
                    changed = true;
                }

                sumX[bestC] += points[i].X;
                sumY[bestC] += points[i].Y;
                counts[bestC]++;
            }

            for (int c = 0; c < k; c++)
            {
                if (counts[c] > 0)
                    centers[c] = new Vector2((float)(sumX[c] / counts[c]), (float)(sumY[c] / counts[c]));
            }

            if (!changed)
                break;
        }

        return assignments;
    }
}
