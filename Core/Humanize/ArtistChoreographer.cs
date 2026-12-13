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
        bool connectedFormOrder = false)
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
                rand);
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
        Random rand)
    {
        int n = items.Count;
        float fgWidth = MathF.Max(1f, fgMaxX - fgMinX);
        float fgHeight = MathF.Max(1f, fgMaxY - fgMinY);
        Vector2 focalTarget = new((fgMinX + fgMaxX) * 0.5f, fgMinY + 0.22f * fgHeight);

        // Pre-sample up to 8 representative points per stroke for fast proximity & zone adjacency
        var samples = new Vector2[n][];
        for (int i = 0; i < n; i++)
            samples[i] = SampleStrokePoints(items[i].Points, maxSamples: 8);

        // 1. Build stroke proximity graph via Union-Find (<= 18 px local neighborhood)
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

        const float neighborhoodDist = 18f;
        const float neighborhoodDistSq = neighborhoodDist * neighborhoodDist;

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

        // Group into connected components
        var compMap = new Dictionary<int, List<int>>();
        for (int i = 0; i < n; i++)
        {
            int root = Find(i);
            if (!compMap.TryGetValue(root, out var list))
            {
                list = new List<int>();
                compMap[root] = list;
            }
            list.Add(i);
        }

        // Split huge connected masses (> 18 strokes or bbox span > 110 px) into cohesive ~90x90 px anatomical sub-zones
        var zones = new List<List<int>>(compMap.Count * 2);
        foreach (var comp in compMap.Values)
        {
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

            float compSpan = Vector2.Distance(new Vector2(cMinX, cMinY), new Vector2(cMaxX, cMaxY));
            if (comp.Count > 18 || (comp.Count >= 4 && compSpan > 110f))
            {
                int kCount = (int)Math.Ceiling(comp.Count / 14.0);
                int kSpan = (int)Math.Ceiling(compSpan / 92.0);
                int k = Math.Clamp(Math.Max(kCount, kSpan), 2, Math.Min(comp.Count, 14));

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
                        zones.Add(subLists[c]);
                }
            }
            else
            {
                zones.Add(comp);
            }
        }

        int zoneCount = zones.Count;
        var zoneCenters = new Vector2[zoneCount];
        var zoneSamples = new List<Vector2>[zoneCount];
        var zoneTotalLen = new float[zoneCount];

        for (int z = 0; z < zoneCount; z++)
        {
            var zList = zones[z];
            Vector2 cSum = Vector2.Zero;
            float lenSum = 0f;
            var zPts = new List<Vector2>(zList.Count * 4);
            for (int i = 0; i < zList.Count; i++)
            {
                int idx = zList[i];
                cSum += centroids[idx];
                lenSum += items[idx].ArcLength;
                var sp = samples[idx];
                // Keep up to 4 points per stroke in zone sample cloud for fast inter-zone distance
                int step = Math.Max(1, sp.Length / 4);
                for (int p = 0; p < sp.Length; p += step)
                    zPts.Add(sp[p]);
            }
            zoneCenters[z] = cSum / zList.Count;
            zoneTotalLen[z] = lenSum;
            zoneSamples[z] = zPts;
        }

        // 2. Upper-Center Focal Starting Anchor:
        //    Pick the zone closest to (fgCenterX, fgMinY + 0.22 * fgHeight), favoring structural mass over tiny dust.
        float maxZoneLen = 1f;
        for (int z = 0; z < zoneCount; z++)
            if (zoneTotalLen[z] > maxZoneLen) maxZoneLen = zoneTotalLen[z];

        int firstZone = 0;
        float bestFocalScore = float.MaxValue;
        for (int z = 0; z < zoneCount; z++)
        {
            Vector2 ctr = zoneCenters[z];
            float dy = MathF.Abs(ctr.Y - focalTarget.Y);
            float dx = MathF.Abs(ctr.X - focalTarget.X);
            float focalDist = MathF.Sqrt(dx * dx * 0.75f + dy * dy);
            float massBonus = (zoneTotalLen[z] / maxZoneLen) * MathF.Min(35f, fgHeight * 0.18f);
            float score = focalDist - massBonus;
            if (score < bestFocalScore)
            {
                bestFocalScore = score;
                firstZone = z;
            }
        }

        // 3. Connected Outward Growth: always advance to the unvisited zone closest to already-drawn strokes
        var zoneUsed = new bool[zoneCount];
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

        var result = new List<HumanStroke>(n + 8);

        // 5. Cohesive Gesture Opener anchored to upper-center focal zone & main foreground silhouette
        if (includeGesturePass)
        {
            var gestureStrokes = SynthesizeCohesiveGesturePass(
                items,
                centroids,
                zones,
                zoneOrder,
                focalTarget,
                fgWidth,
                fgHeight,
                s,
                rand);
            for (int i = 0; i < gestureStrokes.Count; i++)
                gestureStrokes[i].RegionClusterId = 0;
            result.AddRange(gestureStrokes);
        }

        // 4. Local Big Shapes -> Small Shapes Inside Each Zone
        int nextClusterId = 1;
        Vector2? prevCursor = null;

        for (int oi = 0; oi < zoneOrder.Count; oi++)
        {
            int zIdx = zoneOrder[oi];
            var zIndices = zones[zIdx];
            int zCount = zIndices.Count;
            if (zCount == 0) continue;

            // Rank strokes locally within this zone by ImportanceScore & ArcLength
            var localRanked = zIndices
                .OrderByDescending(idx => items[idx].ImportanceScore)
                .ThenByDescending(idx => items[idx].ArcLength)
                .ToArray();

            int localMacroCount = Math.Max(1, (int)Math.Round(zCount * 0.25));
            if (localMacroCount > zCount) localMacroCount = zCount;

            int localRem = zCount - localMacroCount;
            int localMicroCount = localRem >= 2
                ? Math.Clamp((int)Math.Round(zCount * 0.30), 1, localRem - 1)
                : (zCount == 3 ? 1 : 0);
            int localSecondaryCount = zCount - localMacroCount - localMicroCount;

            var localMacro = new List<HumanStroke>(localMacroCount);
            var localSecondary = new List<HumanStroke>(localSecondaryCount);
            var localMicro = new List<HumanStroke>(localMicroCount);

            for (int r = 0; r < zCount; r++)
            {
                var st = items[localRanked[r]];
                if (r < localMacroCount)
                {
                    st.Tier = StrokeTier.MacroStructure;
                    st.SpeedMultiplier = 1.05;
                    st.AllowOvershoot = true;
                    localMacro.Add(st);
                }
                else if (r < localMacroCount + localSecondaryCount)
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

            int cid = nextClusterId++;

            // Order local Macro -> Secondary -> Micro contiguously, chaining from prevCursor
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
                    focalAnchor: focalTarget);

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

    private static List<HumanStroke> SynthesizeCohesiveGesturePass(
        List<HumanStroke> items,
        Vector2[] centroids,
        List<List<int>> zones,
        List<int> zoneOrder,
        Vector2 focalTarget,
        float fgWidth,
        float fgHeight,
        double strength,
        Random rand)
    {
        float fgDiag = MathF.Max(1f, MathF.Sqrt(fgWidth * fgWidth + fgHeight * fgHeight));
        float minGestureLen = MathF.Max(14f, fgDiag * 0.08f);

        // Collect strong structural strokes from the upper-center focal zone and main connected zones first
        var scored = new List<(int idx, float score)>(items.Count);
        int maxZonesToUse = Math.Max(1, Math.Min(zoneOrder.Count, 4));
        var primaryIndices = new HashSet<int>();
        for (int oi = 0; oi < maxZonesToUse; oi++)
        {
            foreach (int idx in zones[zoneOrder[oi]])
                primaryIndices.Add(idx);
        }

        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].ArcLength < minGestureLen && items.Count > 4) continue;
            float distFocal = Vector2.Distance(centroids[i], focalTarget) / fgDiag;
            float primaryBonus = primaryIndices.Contains(i) ? 0.35f : 0f;
            float score = items[i].ImportanceScore + primaryBonus - distFocal * 0.45f;
            scored.Add((i, score));
        }

        if (scored.Count == 0)
        {
            for (int i = 0; i < items.Count; i++)
                scored.Add((i, items[i].ArcLength));
        }

        scored.Sort((a, b) => b.score.CompareTo(a.score));
        int targetCount = Math.Clamp(scored.Count, Math.Min(4, scored.Count), 8);

        var selected = new List<HumanStroke>(targetCount);
        for (int i = 0; i < targetCount; i++)
        {
            var src = items[scored[i].idx];
            if (src.Points.Count < 2) continue;

            float eps = Math.Clamp(src.ArcLength * 0.06f, 5.0f, 14.0f);
            var simplified = CsiCurveFitter.RamerDouglasPeucker(src.Points, eps);
            if (simplified.Count < 2) continue;

            var smooth = CsiCurveFitter.FitCentripetalCatmullRom(simplified, uniformStepPx: 3.5f);
            var loose = CsiCurveFitter.ApplyTierHandDrift(smooth, StrokeTier.Gesture, Math.Max(0.4, strength), jitterScale: 1.0, rng: rand, highFidelity: false);

            selected.Add(new HumanStroke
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

        // Order gesture arcs contiguously starting from upper-center focal anchor
        return OrderClusterStrokes(selected, (int)MathF.Ceiling(fgWidth), (int)MathF.Ceiling(fgHeight), strength, rand, startFromFocal: true, previousCursor: null, focalAnchor: focalTarget);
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
        Vector2? focalAnchor = null)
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
        if (previousCursor.HasValue)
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
            if (idx1 >= 0 && d1 <= maxLocal) candCount = 2;
            if (candCount == 2 && idx2 >= 0 && d2 <= maxLocal) candCount = 3;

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
