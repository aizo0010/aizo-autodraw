using System;
using System.Collections.Generic;
using System.Numerics;

namespace AizoAutoDraw.Core.Humanize;

public static class CsiCurveFitter
{
    private const float LegacyCornerDotThreshold = 0.70710678f; // cos(45 deg)
    private const float HighFidelityCornerDotThreshold = 0.81915204f; // cos(35 deg)
    private const float HairpinFoldbackDotThreshold = -0.81915204f; // cos(145 deg)

    public static List<HumanStroke> FitCsiStrokes(
        IReadOnlyList<List<Vector2>> rawChains,
        double humanizeStrength = 0.5,
        double jitterScale = 1.0,
        int maxStrokeLengthPx = 450,
        Random? rng = null,
        StrokeTier defaultTier = StrokeTier.SecondaryRegion,
        bool highFidelity = true,
        bool splitAtCorners = true)
    {
        if (rawChains is null || rawChains.Count == 0)
            return new List<HumanStroke>();

        double s = Math.Clamp(humanizeStrength, 0.0, 1.0);
        double jScale = Math.Clamp(jitterScale, 0.0, 2.0);
        float maxLenPx = Math.Max(40, maxStrokeLengthPx);
        var rand = rng ?? Random.Shared;

        // 1. Copy non-empty chains
        var working = new List<List<Vector2>>(rawChains.Count);
        for (int i = 0; i < rawChains.Count; i++)
        {
            var chain = rawChains[i];
            if (chain is not null && chain.Count >= 2)
                working.Add(new List<Vector2>(chain));
        }

        if (working.Count == 0)
            return new List<HumanStroke>();

        // 2. Tangent-aligned endpoint merging (3..8 px gap, tangent alignment dot > 0.80)
        float mergeRadius = (float)(3.5 + 4.5 * s);
        var merged = MergeTangentAlignedChains(working, mergeRadius, minTangentDot: 0.80f, maxMergedLengthPx: maxLenPx * 2.5f);

        // 3. Fit CSI spans with exact sharp-corner preservation (> 35 deg in highFidelity, > 45 deg legacy)
        float cornerDotThreshold = highFidelity ? HighFidelityCornerDotThreshold : LegacyCornerDotThreshold;
        float rdpEpsilon = highFidelity ? (0.35f + 0.25f * (float)s) : (float)(1.0 + 1.4 * s);
        float resampleStep = highFidelity ? (1.0f + 0.25f * (float)s) : (float)(1.8 + 0.4 * s);
        double defaultSpeed = GetDefaultSpeedMultiplier(defaultTier);
        bool allowOvershoot = defaultTier is StrokeTier.Gesture or StrokeTier.MacroStructure or StrokeTier.MarkerFill;

        List<Vector2>? FitSingleSpan(List<Vector2> seg)
        {
            if (seg.Count < 2) return null;
            var prepped = highFidelity ? FairPixelStaircases(seg) : seg;
            var simplified = RamerDouglasPeucker(prepped, rdpEpsilon);
            var splinePts = FitCentripetalCatmullRom(simplified, resampleStep);
            if (splinePts.Count < 2) return null;
            return ApplyTierHandDrift(splinePts, defaultTier, s, jScale, rand, highFidelity);
        }

        var result = new List<HumanStroke>(merged.Count);

        for (int i = 0; i < merged.Count; i++)
        {
            var cornerParts = SplitAtTrueCorners(merged[i], cornerDotThreshold);

            if (splitAtCorners)
            {
                for (int j = 0; j < cornerParts.Count; j++)
                {
                    var lengthBounded = SubdivideExcessivelyLong(cornerParts[j], maxLenPx);
                    for (int k = 0; k < lengthBounded.Count; k++)
                    {
                        var fitted = FitSingleSpan(lengthBounded[k]);
                        if (fitted is null || fitted.Count < 2) continue;
                        result.Add(new HumanStroke
                        {
                            Points = fitted,
                            Tier = defaultTier,
                            RegionClusterId = 0,
                            ArcLength = HumanStrokeGeometry.ComputeArcLength(fitted),
                            ImportanceScore = 0f,
                            AllowOvershoot = allowOvershoot,
                            SpeedMultiplier = defaultSpeed
                        });
                    }
                }
            }
            else
            {
                // Continuous sharp-corner sweep: break Catmull-Rom continuity AT every sharp corner vertex
                // (preserving 0.000 px corner sharpness), then keep the pen DOWN across non-hairpin corners
                // up to maxStrokeLengthPx to eliminate 2x-3x unnecessary pen-lifts.
                List<Vector2>? currentStroke = null;
                float currentLen = 0f;

                void FlushCurrent()
                {
                    if (currentStroke is not null && currentStroke.Count >= 2)
                    {
                        result.Add(new HumanStroke
                        {
                            Points = currentStroke,
                            Tier = defaultTier,
                            RegionClusterId = 0,
                            ArcLength = currentLen,
                            ImportanceScore = 0f,
                            AllowOvershoot = allowOvershoot,
                            SpeedMultiplier = defaultSpeed
                        });
                    }
                    currentStroke = null;
                    currentLen = 0f;
                }

                for (int j = 0; j < cornerParts.Count; j++)
                {
                    var lengthBounded = SubdivideExcessivelyLong(cornerParts[j], maxLenPx);
                    for (int k = 0; k < lengthBounded.Count; k++)
                    {
                        var fitted = FitSingleSpan(lengthBounded[k]);
                        if (fitted is null || fitted.Count < 2) continue;

                        float spanLen = HumanStrokeGeometry.ComputeArcLength(fitted);

                        if (currentStroke is null)
                        {
                            currentStroke = fitted;
                            currentLen = spanLen;
                            continue;
                        }

                        bool exceedsMaxLen = (currentLen + spanLen) > maxLenPx;
                        bool endpointsTouch = Vector2.DistanceSquared(currentStroke[^1], fitted[0]) <= 2.25f;
                        bool isHairpin = false;
                        if (endpointsTouch && currentStroke.Count >= 2 && fitted.Count >= 2)
                        {
                            Vector2 vIn = currentStroke[^1] - currentStroke[Math.Max(0, currentStroke.Count - 3)];
                            Vector2 vOut = fitted[Math.Min(fitted.Count - 1, 2)] - fitted[0];
                            float lIn = vIn.Length();
                            float lOut = vOut.Length();
                            if (lIn > 1e-4f && lOut > 1e-4f)
                            {
                                float dot = Vector2.Dot(vIn / lIn, vOut / lOut);
                                isHairpin = dot < HairpinFoldbackDotThreshold;
                            }
                        }

                        if (!endpointsTouch || exceedsMaxLen || isHairpin)
                        {
                            FlushCurrent();
                            currentStroke = fitted;
                            currentLen = spanLen;
                        }
                        else
                        {
                            bool sameVertex = Vector2.DistanceSquared(currentStroke[^1], fitted[0]) < 1e-4f;
                            for (int p = sameVertex ? 1 : 0; p < fitted.Count; p++)
                                currentStroke.Add(fitted[p]);
                            currentLen += spanLen;
                        }
                    }
                }

                FlushCurrent();
            }
        }

        return result;
    }

    public static List<Vector2> ApplyTierHandDrift(
        IReadOnlyList<Vector2> points,
        StrokeTier tier,
        double humanizeStrength = 0.5,
        double jitterScale = 1.0,
        Random? rng = null,
        bool highFidelity = true)
    {
        if (points is null || points.Count == 0)
            return new List<Vector2>();

        double jScale = Math.Clamp(jitterScale, 0.0, 2.0);
        if (points.Count <= 2 || jScale <= 0.001)
            return new List<Vector2>(points);

        if (highFidelity && tier == StrokeTier.MicroDetail)
            return new List<Vector2>(points);

        int count = points.Count;
        float[] cumLen = new float[count];
        cumLen[0] = 0f;
        for (int i = 1; i < count; i++)
            cumLen[i] = cumLen[i - 1] + Vector2.Distance(points[i - 1], points[i]);

        float totalLen = cumLen[count - 1];
        if (totalLen < (highFidelity ? 20f : 2.5f))
            return new List<Vector2>(points);

        var rand = rng ?? Random.Shared;
        double s = Math.Clamp(humanizeStrength, 0.0, 1.0);

        float baseAmp;
        if (highFidelity)
        {
            float lenScale = MathF.Min(1f, (totalLen - 16f) / 36f);
            float hiFiBase = (float)((0.25 + 0.20 * s) * jScale); // <= 0.35*jScale at 50%, <= 0.45*jScale at 100%
            float tierMul = tier switch
            {
                StrokeTier.Gesture => 2.10f,
                StrokeTier.MarkerFill => 0.90f,
                StrokeTier.MacroStructure => 1.00f,
                StrokeTier.SecondaryRegion => 0.90f,
                StrokeTier.CrossHatch => 0.85f,
                StrokeTier.MicroDetail => 0.00f,
                _ => 0.90f
            };
            baseAmp = hiFiBase * tierMul * (0.85f + 0.15f * (float)rand.NextDouble()) * MathF.Max(0f, lenScale);
            if (baseAmp <= 1e-4f)
                return new List<Vector2>(points);
        }
        else
        {
            float tierMul = tier switch
            {
                StrokeTier.Gesture => 1.65f,
                StrokeTier.MarkerFill => 1.25f,
                StrokeTier.MacroStructure => 0.92f,
                StrokeTier.SecondaryRegion => 0.78f,
                StrokeTier.CrossHatch => 0.72f,
                StrokeTier.MicroDetail => 0.42f,
                _ => 0.80f
            };

            float lenScale = MathF.Min(1f, totalLen / 20f);
            baseAmp = (float)((0.28 + 0.86 * s) * jScale) * tierMul * (0.82f + 0.18f * (float)rand.NextDouble()) * lenScale;
        }

        // Precompute sharp-corner damping mask for highFidelity so drift tapers strictly to 0 near corners (cornerFactor > 0.25)
        float[]? cornerDamp = null;
        if (highFidelity)
        {
            cornerDamp = new float[count];
            for (int i = 0; i < count; i++)
                cornerDamp[i] = 1f;

            for (int i = 1; i < count - 1; i++)
            {
                Vector2 v1 = points[i] - points[i - 1];
                Vector2 v2 = points[i + 1] - points[i];
                float l1 = v1.Length();
                float l2 = v2.Length();
                if (l1 < 1e-4f || l2 < 1e-4f) continue;

                float dot = Math.Clamp(Vector2.Dot(v1 / l1, v2 / l2), -1f, 1f);
                float cf = (1f - dot) * 0.5f;
                if (cf > 0.25f)
                {
                    cornerDamp[i] = 0f;
                    if (i - 1 > 0) cornerDamp[i - 1] = MathF.Min(cornerDamp[i - 1], 0.35f);
                    if (i + 1 < count - 1) cornerDamp[i + 1] = MathF.Min(cornerDamp[i + 1], 0.35f);
                }
                else if (cf > 0.12f)
                {
                    float d = (0.25f - cf) / 0.13f;
                    cornerDamp[i] = MathF.Min(cornerDamp[i], d);
                }
            }
        }

        // Smooth Ornstein-Uhlenbeck postural drift
        float[] ou = new float[count];
        float state = 0f;
        for (int i = 1; i < count - 1; i++)
        {
            state = 0.89f * state + 0.28f * NextGaussian(rand);
            ou[i] = state;
        }

        float[] tmp = new float[count];
        for (int pass = 0; pass < 3; pass++)
        {
            tmp[0] = 0f;
            tmp[count - 1] = 0f;
            for (int i = 1; i < count - 1; i++)
                tmp[i] = 0.25f * ou[i - 1] + 0.50f * ou[i] + 0.25f * ou[i + 1];
            Array.Copy(tmp, ou, count);
        }

        float maxAbs = 0f;
        for (int i = 1; i < count - 1; i++)
        {
            float a = MathF.Abs(ou[i]);
            if (a > maxAbs) maxAbs = a;
        }
        if (maxAbs > 1e-4f)
        {
            float inv = 1f / maxAbs;
            for (int i = 1; i < count - 1; i++)
                ou[i] *= inv;
        }

        float cycles = Math.Clamp(totalLen / 120f, 0.65f, 2.5f);
        float sign = rand.Next(2) == 0 ? 1f : -1f;
        float phase1 = (float)(rand.NextDouble() * Math.PI * 2.0);
        float phase2 = (float)(rand.NextDouble() * Math.PI * 2.0);

        var result = new List<Vector2>(count) { points[0] };
        for (int i = 1; i < count - 1; i++)
        {
            Vector2 tangent = points[i + 1] - points[i - 1];
            float tLen = tangent.Length();
            if (tLen < 1e-4f)
            {
                tangent = points[i] - points[i - 1];
                tLen = tangent.Length();
            }
            if (tLen < 1e-4f)
            {
                result.Add(points[i]);
                continue;
            }

            Vector2 perp = new(-tangent.Y / tLen, tangent.X / tLen);
            float u = cumLen[i] / totalLen;
            float envelope = MathF.Pow(MathF.Sin(MathF.PI * u), 0.85f);
            if (cornerDamp is not null)
                envelope *= cornerDamp[i];

            float wave = Math.Clamp(
                0.48f * ou[i]
                + 0.16f * sign
                + 0.24f * MathF.Sin(2f * MathF.PI * cycles * u + phase1)
                + 0.12f * MathF.Sin(2f * MathF.PI * (cycles * 1.732f) * u + phase2),
                -1f, 1f);

            result.Add(points[i] + perp * (baseAmp * envelope * wave));
        }

        result.Add(points[count - 1]);
        return result;
    }

    public static void ClampPointsToMask(List<Vector2> points, byte[,] mask)
    {
        if (points is null || points.Count == 0 || mask is null)
            return;

        int width = mask.GetLength(0);
        int height = mask.GetLength(1);
        if (width <= 0 || height <= 0)
            return;

        for (int i = 0; i < points.Count; i++)
        {
            Vector2 p = points[i];
            int rx = (int)MathF.Round(p.X);
            int ry = (int)MathF.Round(p.Y);
            if (rx >= 0 && rx < width && ry >= 0 && ry < height && mask[rx, ry] != 0)
                continue;

            int cx = Math.Clamp(rx, 0, width - 1);
            int cy = Math.Clamp(ry, 0, height - 1);
            if (mask[cx, cy] != 0)
            {
                points[i] = new Vector2(cx, cy);
                continue;
            }

            int bestX = -1, bestY = -1;
            float bestDistSq = float.MaxValue;
            int minY = Math.Max(0, cy - 2);
            int maxY = Math.Min(height - 1, cy + 2);
            int minX = Math.Max(0, cx - 2);
            int maxX = Math.Min(width - 1, cx + 2);

            for (int ny = minY; ny <= maxY; ny++)
            for (int nx = minX; nx <= maxX; nx++)
            {
                if (mask[nx, ny] == 0) continue;
                float dx = nx - p.X;
                float dy = ny - p.Y;
                float dSq = dx * dx + dy * dy;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestX = nx;
                    bestY = ny;
                }
            }

            if (bestX >= 0)
            {
                points[i] = new Vector2(bestX, bestY);
            }
            else
            {
                points[i] = new Vector2(cx, cy);
            }
        }
    }

    public static List<Vector2> RamerDouglasPeucker(IReadOnlyList<Vector2> points, float epsilon)
    {
        if (points is null || points.Count == 0)
            return new List<Vector2>();
        if (points.Count <= 2 || epsilon <= 1e-4f)
            return new List<Vector2>(points);

        int n = points.Count;
        var keep = new bool[n];
        keep[0] = true;
        keep[n - 1] = true;

        var stack = new Stack<(int start, int end)>();
        stack.Push((0, n - 1));
        float epsSq = epsilon * epsilon;

        while (stack.Count > 0)
        {
            var (start, end) = stack.Pop();
            if (end - start <= 1) continue;

            Vector2 a = points[start];
            Vector2 b = points[end];
            float maxDistSq = -1f;
            int maxIdx = -1;

            for (int i = start + 1; i < end; i++)
            {
                float dSq = PointToSegmentDistanceSquared(points[i], a, b);
                if (dSq > maxDistSq)
                {
                    maxDistSq = dSq;
                    maxIdx = i;
                }
            }

            if (maxIdx > start && maxDistSq > epsSq)
            {
                keep[maxIdx] = true;
                stack.Push((start, maxIdx));
                stack.Push((maxIdx, end));
            }
        }

        var simplified = new List<Vector2>();
        for (int i = 0; i < n; i++)
        {
            if (keep[i])
                simplified.Add(points[i]);
        }

        return simplified;
    }

    public static List<Vector2> FitCentripetalCatmullRom(IReadOnlyList<Vector2> controlPoints, float uniformStepPx = 2.0f)
    {
        if (controlPoints is null || controlPoints.Count == 0)
            return new List<Vector2>();

        // Deduplicate near-identical adjacent control points
        var pts = new List<Vector2>(controlPoints.Count) { controlPoints[0] };
        for (int i = 1; i < controlPoints.Count; i++)
        {
            if (Vector2.DistanceSquared(pts[^1], controlPoints[i]) > 1e-4f)
                pts.Add(controlPoints[i]);
        }

        if (pts.Count == 1)
            return pts;

        float step = Math.Clamp(uniformStepPx, 0.5f, 12.0f);
        if (pts.Count == 2)
            return ResampleUniformArcLength(pts, step);

        int n = pts.Count;
        var dense = new List<Vector2>(n * 8) { pts[0] };

        for (int i = 0; i < n - 1; i++)
        {
            Vector2 p0 = i == 0 ? (2f * pts[0] - pts[1]) : pts[i - 1];
            Vector2 p1 = pts[i];
            Vector2 p2 = pts[i + 1];
            Vector2 p3 = i + 2 >= n ? (2f * pts[n - 1] - pts[n - 2]) : pts[i + 2];

            float segLen = Vector2.Distance(p1, p2);
            int samples = Math.Clamp((int)MathF.Ceiling(segLen * 2f), 4, 64);

            // Centripetal knot spacing (alpha = 0.5)
            float t0 = 0f;
            float t1 = t0 + MathF.Max(MathF.Sqrt(Vector2.Distance(p0, p1)), 1e-3f);
            float t2 = t1 + MathF.Max(MathF.Sqrt(Vector2.Distance(p1, p2)), 1e-3f);
            float t3 = t2 + MathF.Max(MathF.Sqrt(Vector2.Distance(p2, p3)), 1e-3f);

            for (int k = 1; k <= samples; k++)
            {
                float t = t1 + (t2 - t1) * (k / (float)samples);
                Vector2 pt = EvaluateCatmullRom(p0, p1, p2, p3, t0, t1, t2, t3, t);
                dense.Add(pt);
            }
        }

        // Preserve exact endpoints
        dense[0] = pts[0];
        dense[^1] = pts[^1];
        return ResampleUniformArcLength(dense, step);
    }

    public static List<Vector2> ResampleUniformArcLength(IReadOnlyList<Vector2> points, float stepPx)
    {
        if (points is null || points.Count <= 1)
            return points is null ? new List<Vector2>() : new List<Vector2>(points);

        float step = MathF.Max(0.5f, stepPx);
        float totalLen = HumanStrokeGeometry.ComputeArcLength(points);
        if (totalLen <= step * 1.1f)
            return new List<Vector2> { points[0], points[^1] };

        int targetSegments = Math.Max(1, (int)MathF.Round(totalLen / step));
        float actualStep = totalLen / targetSegments;

        var resampled = new List<Vector2>(targetSegments + 1) { points[0] };
        int segIdx = 0;
        float segStartDist = 0f;
        float segLen = Vector2.Distance(points[0], points[1]);

        for (int s = 1; s < targetSegments; s++)
        {
            float targetDist = s * actualStep;
            while (segIdx < points.Count - 2 && segStartDist + segLen < targetDist)
            {
                segStartDist += segLen;
                segIdx++;
                segLen = Vector2.Distance(points[segIdx], points[segIdx + 1]);
            }

            float localT = segLen > 1e-5f ? Math.Clamp((targetDist - segStartDist) / segLen, 0f, 1f) : 0f;
            resampled.Add(Vector2.Lerp(points[segIdx], points[segIdx + 1], localT));
        }

        resampled.Add(points[^1]);
        return resampled;
    }

    private static List<List<Vector2>> MergeTangentAlignedChains(
        List<List<Vector2>> chains,
        float maxGapPx,
        float minTangentDot,
        float maxMergedLengthPx)
    {
        if (chains.Count <= 1)
            return chains;

        int n = chains.Count;
        var removed = new bool[n];
        var lengths = new float[n];
        for (int i = 0; i < n; i++)
            lengths[i] = HumanStrokeGeometry.ComputeArcLength(chains[i]);

        float maxGapSq = maxGapPx * maxGapPx;

        bool mergedAny = true;
        while (mergedAny)
        {
            mergedAny = false;

            for (int i = 0; i < n; i++)
            {
                if (removed[i]) continue;
                var a = chains[i];
                if (a.Count < 2 || IsClosedLoop(a)) continue;

                int bestJ = -1;
                int bestMode = -1; // 0: A->B, 1: A->rev(B), 2: B->A, 3: rev(A)->B
                float bestScore = float.NegativeInfinity;

                Vector2 aStart = a[0];
                Vector2 aEnd = a[^1];
                Vector2 aStartOut = ComputeEndOutwardTangent(a, atEnd: false);
                Vector2 aEndOut = ComputeEndOutwardTangent(a, atEnd: true);

                for (int j = i + 1; j < n; j++)
                {
                    if (removed[j]) continue;
                    var b = chains[j];
                    if (b.Count < 2 || IsClosedLoop(b)) continue;
                    if (lengths[i] + lengths[j] > maxMergedLengthPx) continue;

                    Vector2 bStart = b[0];
                    Vector2 bEnd = b[^1];
                    Vector2 bStartOut = ComputeEndOutwardTangent(b, atEnd: false);
                    Vector2 bEndOut = ComputeEndOutwardTangent(b, atEnd: true);

                    EvaluateMergeCandidate(aEnd, aEndOut, bStart, -bStartOut, maxGapSq, minTangentDot, 0, j, ref bestJ, ref bestMode, ref bestScore);
                    EvaluateMergeCandidate(aEnd, aEndOut, bEnd, -bEndOut, maxGapSq, minTangentDot, 1, j, ref bestJ, ref bestMode, ref bestScore);
                    EvaluateMergeCandidate(bEnd, bEndOut, aStart, -aStartOut, maxGapSq, minTangentDot, 2, j, ref bestJ, ref bestMode, ref bestScore);
                    EvaluateMergeCandidate(aStart, aStartOut, bStart, -bStartOut, maxGapSq, minTangentDot, 3, j, ref bestJ, ref bestMode, ref bestScore);
                }

                if (bestJ >= 0)
                {
                    var b = chains[bestJ];
                    List<Vector2> combined;
                    switch (bestMode)
                    {
                        case 0:
                            combined = JoinPolylines(a, b);
                            break;
                        case 1:
                            b.Reverse();
                            combined = JoinPolylines(a, b);
                            break;
                        case 2:
                            combined = JoinPolylines(b, a);
                            break;
                        default:
                            a.Reverse();
                            combined = JoinPolylines(a, b);
                            break;
                    }

                    chains[i] = combined;
                    lengths[i] = HumanStrokeGeometry.ComputeArcLength(combined);
                    removed[bestJ] = true;
                    mergedAny = true;
                }
            }
        }

        var result = new List<List<Vector2>>(n);
        for (int i = 0; i < n; i++)
        {
            if (!removed[i])
                result.Add(chains[i]);
        }

        return result;
    }

    private static void EvaluateMergeCandidate(
        Vector2 pFrom,
        Vector2 tFrom,
        Vector2 pTo,
        Vector2 tToContinue,
        float maxGapSq,
        float minTangentDot,
        int mode,
        int candidateIdx,
        ref int bestJ,
        ref int bestMode,
        ref float bestScore)
    {
        Vector2 gap = pTo - pFrom;
        float distSq = gap.LengthSquared();
        if (distSq > maxGapSq) return;

        float tangentDot = Vector2.Dot(tFrom, tToContinue);
        if (tangentDot <= minTangentDot) return;

        // If endpoints are separated by > 1.5 px, ensure the bridge vector also aligns with both tangents
        if (distSq > 2.25f)
        {
            Vector2 bridgeDir = gap / MathF.Sqrt(distSq);
            if (Vector2.Dot(tFrom, bridgeDir) < 0.72f || Vector2.Dot(bridgeDir, tToContinue) < 0.72f)
                return;
        }

        float dist = MathF.Sqrt(distSq);
        float score = tangentDot * 2.0f - dist * 0.15f;
        if (score > bestScore)
        {
            bestScore = score;
            bestJ = candidateIdx;
            bestMode = mode;
        }
    }

    private static Vector2 ComputeEndOutwardTangent(List<Vector2> chain, bool atEnd)
    {
        int n = chain.Count;
        int span = Math.Min(5, n - 1);
        Vector2 v = atEnd
            ? (chain[n - 1] - chain[n - 1 - span])
            : (chain[0] - chain[span]);

        float len = v.Length();
        if (len < 1e-4f)
        {
            v = atEnd ? (chain[n - 1] - chain[n - 2]) : (chain[0] - chain[1]);
            len = v.Length();
        }

        return len > 1e-4f ? (v / len) : Vector2.UnitX;
    }

    private static List<Vector2> JoinPolylines(List<Vector2> first, List<Vector2> second)
    {
        bool samePt = Vector2.DistanceSquared(first[^1], second[0]) < 1e-4f;
        var merged = new List<Vector2>(first.Count + second.Count);
        merged.AddRange(first);
        for (int i = samePt ? 1 : 0; i < second.Count; i++)
            merged.Add(second[i]);
        return merged;
    }

    private static bool IsClosedLoop(List<Vector2> chain) =>
        chain.Count >= 6 && Vector2.DistanceSquared(chain[0], chain[^1]) <= 2.25f;

    private static List<Vector2> FairPixelStaircases(List<Vector2> seg)
    {
        int n = seg.Count;
        if (n <= 4)
            return seg;

        // Gently fair only 1-px pixel-grid staircase steps while preserving endpoints and any true corners
        var faired = new List<Vector2>(n) { seg[0] };
        for (int i = 1; i < n - 1; i++)
        {
            Vector2 prev = seg[i - 1];
            Vector2 cur = seg[i];
            Vector2 next = seg[i + 1];

            float dPrev = Vector2.Distance(prev, cur);
            float dNext = Vector2.Distance(cur, next);
            if (dPrev <= 1.5f && dNext <= 1.5f)
            {
                Vector2 vIn = cur - seg[Math.Max(0, i - 2)];
                Vector2 vOut = seg[Math.Min(n - 1, i + 2)] - cur;
                float lIn = vIn.Length();
                float lOut = vOut.Length();
                float macroDot = (lIn > 1e-4f && lOut > 1e-4f)
                    ? Vector2.Dot(vIn / lIn, vOut / lOut)
                    : 1f;

                if (macroDot > 0.85f)
                {
                    faired.Add(0.30f * prev + 0.40f * cur + 0.30f * next);
                    continue;
                }
            }

            faired.Add(cur);
        }
        faired.Add(seg[n - 1]);
        return faired;
    }

    private static List<List<Vector2>> SplitAtTrueCorners(List<Vector2> chain, float cornerDotThreshold)
    {
        int n = chain.Count;
        if (n < 3)
            return new List<List<Vector2>> { chain };

        // Compute cumulative arc length so corner detection works uniformly for BOTH dense 1-px pixel chains
        // and sparse polygon vertex chains (e.g., star / anime eye vertices).
        float[] cumLen = new float[n];
        cumLen[0] = 0f;
        for (int i = 1; i < n; i++)
            cumLen[i] = cumLen[i - 1] + Vector2.Distance(chain[i - 1], chain[i]);

        float totalLen = cumLen[n - 1];
        if (totalLen < 4.0f)
            return new List<List<Vector2>> { chain };

        const float minChordPx = 3.2f;
        var cornerDot = new float[n];
        for (int i = 0; i < n; i++)
            cornerDot[i] = 1f;

        for (int i = 1; i < n - 1; i++)
        {
            int back = i - 1;
            while (back > 0 && (cumLen[i] - cumLen[back]) < minChordPx)
                back--;

            int fwd = i + 1;
            while (fwd < n - 1 && (cumLen[fwd] - cumLen[i]) < minChordPx)
                fwd++;

            Vector2 vIn = chain[i] - chain[back];
            Vector2 vOut = chain[fwd] - chain[i];
            float lIn = vIn.Length();
            float lOut = vOut.Length();
            if (lIn < 1.5f || lOut < 1.5f) continue;

            cornerDot[i] = Math.Clamp(Vector2.Dot(vIn / lIn, vOut / lOut), -1f, 1f);
        }

        // Non-maximum suppression on sharpness (minimum dot) so each true corner produces one clean split
        var splitIndices = new List<int>();
        const float minSplitArcSpacing = 3.5f;
        float lastSplitArc = 0f;

        for (int i = 1; i < n - 1; i++)
        {
            if (cornerDot[i] >= cornerDotThreshold) continue;

            bool isLocalSharpest = true;
            for (int k = i - 1; k >= 1 && (cumLen[i] - cumLen[k]) <= 3.5f; k--)
            {
                if (cornerDot[k] <= cornerDot[i])
                {
                    isLocalSharpest = false;
                    break;
                }
            }
            if (isLocalSharpest)
            {
                for (int k = i + 1; k < n - 1 && (cumLen[k] - cumLen[i]) <= 3.5f; k++)
                {
                    if (cornerDot[k] < cornerDot[i])
                    {
                        isLocalSharpest = false;
                        break;
                    }
                }
            }

            if (isLocalSharpest
                && (cumLen[i] - lastSplitArc) >= minSplitArcSpacing
                && (totalLen - cumLen[i]) >= minSplitArcSpacing)
            {
                splitIndices.Add(i);
                lastSplitArc = cumLen[i];
            }
        }

        if (splitIndices.Count == 0)
            return new List<List<Vector2>> { chain };

        var parts = new List<List<Vector2>>(splitIndices.Count + 1);
        int start = 0;
        for (int s = 0; s < splitIndices.Count; s++)
        {
            int cut = splitIndices[s];
            parts.Add(chain.GetRange(start, cut - start + 1)); // 1-px overlap preserves crisp corner vertex
            start = cut;
        }
        parts.Add(chain.GetRange(start, n - start));
        return parts;
    }

    private static List<List<Vector2>> SubdivideExcessivelyLong(List<Vector2> chain, float maxStrokeLengthPx)
    {
        float totalLen = HumanStrokeGeometry.ComputeArcLength(chain);
        if (totalLen <= maxStrokeLengthPx || chain.Count < 10)
            return new List<List<Vector2>> { chain };

        int n = chain.Count;
        float[] cumLen = new float[n];
        cumLen[0] = 0f;
        for (int i = 1; i < n; i++)
            cumLen[i] = cumLen[i - 1] + Vector2.Distance(chain[i - 1], chain[i]);

        var parts = new List<List<Vector2>>();
        int startIdx = 0;
        const int minSegPts = 6;

        while (startIdx < n - 1)
        {
            float remLen = totalLen - cumLen[startIdx];
            if (remLen <= maxStrokeLengthPx || (n - startIdx) <= minSegPts * 2)
            {
                parts.Add(chain.GetRange(startIdx, n - startIdx));
                break;
            }

            // Target cut near maxStrokeLengthPx (balanced if final tail would be tiny)
            float targetSpan = (remLen <= maxStrokeLengthPx * 1.35f) ? (remLen * 0.5f) : (maxStrokeLengthPx * 0.90f);
            float targetCum = cumLen[startIdx] + targetSpan;

            int idealIdx = startIdx + minSegPts;
            while (idealIdx < n - minSegPts && cumLen[idealIdx] < targetCum)
                idealIdx++;

            // Search locally for sharpest corner or cleanest curvature minimum near idealIdx
            int lo = Math.Max(startIdx + minSegPts, idealIdx - 12);
            int hi = Math.Min(n - minSegPts, idealIdx + 12);
            int bestCut = idealIdx;
            float bestDot = 2f; // lower dot = sharper corner (preferred natural pen lift)

            for (int k = lo; k <= hi; k++)
            {
                int w = Math.Min(3, Math.Min(k - startIdx, n - 1 - k));
                if (w < 1) continue;
                Vector2 vIn = chain[k] - chain[k - w];
                Vector2 vOut = chain[k + w] - chain[k];
                float l1 = vIn.Length();
                float l2 = vOut.Length();
                if (l1 < 1e-4f || l2 < 1e-4f) continue;
                float dot = Vector2.Dot(vIn / l1, vOut / l2);
                if (dot < bestDot)
                {
                    bestDot = dot;
                    bestCut = k;
                }
            }

            parts.Add(chain.GetRange(startIdx, bestCut - startIdx + 1));
            startIdx = bestCut; // 1-px overlap
        }

        return parts;
    }

    private static Vector2 EvaluateCatmullRom(
        Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3,
        float t0, float t1, float t2, float t3, float t)
    {
        Vector2 a1 = ((t1 - t) / (t1 - t0)) * p0 + ((t - t0) / (t1 - t0)) * p1;
        Vector2 a2 = ((t2 - t) / (t2 - t1)) * p1 + ((t - t1) / (t2 - t1)) * p2;
        Vector2 a3 = ((t3 - t) / (t3 - t2)) * p2 + ((t - t2) / (t3 - t2)) * p3;

        Vector2 b1 = ((t2 - t) / (t2 - t0)) * a1 + ((t - t0) / (t2 - t0)) * a2;
        Vector2 b2 = ((t3 - t) / (t3 - t1)) * a2 + ((t - t1) / (t3 - t1)) * a3;

        return ((t2 - t) / (t2 - t1)) * b1 + ((t - t1) / (t2 - t1)) * b2;
    }

    private static float PointToSegmentDistanceSquared(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float lenSq = ab.LengthSquared();
        if (lenSq < 1e-6f)
            return Vector2.DistanceSquared(p, a);

        float t = Math.Clamp(Vector2.Dot(p - a, ab) / lenSq, 0f, 1f);
        Vector2 proj = a + ab * t;
        return Vector2.DistanceSquared(p, proj);
    }

    private static double GetDefaultSpeedMultiplier(StrokeTier tier) => tier switch
    {
        StrokeTier.Gesture => 1.35,
        StrokeTier.MarkerFill => 1.25,
        StrokeTier.CrossHatch => 1.15,
        StrokeTier.MacroStructure => 1.05,
        StrokeTier.SecondaryRegion => 1.00,
        StrokeTier.MicroDetail => 0.82,
        _ => 1.00
    };

    private static float NextGaussian(Random rand)
    {
        double u1 = Math.Max(1e-7, 1.0 - rand.NextDouble());
        double u2 = rand.NextDouble();
        return (float)(Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2));
    }
}
