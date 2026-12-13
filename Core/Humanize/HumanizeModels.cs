using System;
using System.Collections.Generic;
using System.Numerics;

namespace AizoAutoDraw.Core.Humanize;

public enum HumanizeStyle
{
    ArtistLineart = 0,
    ShadedSketch = 1,
    SpeedpaintColor = 2
}

public enum HumanizeLineExtractor
{
    CenterlineSkeleton = 0,
    XDoG = 1,
    AutoCanny = 2
}

public enum HumanizeCanvasType
{
    SingleLayer = 0,
    MultiLayer = 1
}

public enum StrokeTier
{
    Gesture = 0,
    MacroStructure = 1,
    SecondaryRegion = 2,
    MicroDetail = 3,
    MarkerFill = 4,
    CrossHatch = 5
}

public enum OpacityMode
{
    Transparency0To95 = 0,
    Opacity100To5 = 1
}

public enum BrushAppPreset
{
    FreeDrawDecimal = 0,
    ArtAppPixels = 1,
    Custom = 2
}

public sealed class BrushToolState
{
    public string? LastSizeText { get; set; }
    public string? LastTranspText { get; set; }
    public int SizeSwitchCount { get; set; }
    public int TranspSwitchCount { get; set; }
    public int TotalSwitchCount => SizeSwitchCount + TranspSwitchCount;
}

public sealed class HumanStroke
{
    public List<Vector2> Points { get; set; } = new();
    public StrokeTier Tier { get; set; } = StrokeTier.SecondaryRegion;
    public int RegionClusterId { get; set; }
    public float ArcLength { get; set; }
    public float ImportanceScore { get; set; }
    public bool AllowOvershoot { get; set; } = true;
    public double SpeedMultiplier { get; set; } = 1.0;
    public int? TargetLayerIndex { get; set; }
    public double? TargetBrushSize { get; set; }
    public int? TargetTransparencyPct { get; set; }
    public float FillBrushRadiusPx { get; set; }
}

public static class HumanStrokeGeometry
{
    public static float ComputeArcLength(IReadOnlyList<Vector2>? points)
    {
        if (points is null || points.Count < 2)
            return 0f;

        float total = 0f;
        for (int i = 1; i < points.Count; i++)
            total += Vector2.Distance(points[i - 1], points[i]);
        return total;
    }

    public static Vector2 ComputeCentroid(IReadOnlyList<Vector2>? points)
    {
        if (points is null || points.Count == 0)
            return Vector2.Zero;

        if (points.Count == 1)
            return points[0];

        // Arc-length weighted centroid so uneven point spacing does not skew spatial clustering
        double wx = 0.0;
        double wy = 0.0;
        double totalLen = 0.0;

        for (int i = 1; i < points.Count; i++)
        {
            Vector2 a = points[i - 1];
            Vector2 b = points[i];
            double segLen = Vector2.Distance(a, b);
            if (segLen <= 1e-6) continue;
            wx += (a.X + b.X) * 0.5 * segLen;
            wy += (a.Y + b.Y) * 0.5 * segLen;
            totalLen += segLen;
        }

        if (totalLen > 1e-5)
            return new Vector2((float)(wx / totalLen), (float)(wy / totalLen));

        double sx = 0.0, sy = 0.0;
        for (int i = 0; i < points.Count; i++)
        {
            sx += points[i].X;
            sy += points[i].Y;
        }
        return new Vector2((float)(sx / points.Count), (float)(sy / points.Count));
    }

    public static (Vector2 Min, Vector2 Max) ComputeBoundingBox(IReadOnlyList<Vector2>? points)
    {
        if (points is null || points.Count == 0)
            return (Vector2.Zero, Vector2.Zero);

        float minX = points[0].X;
        float minY = points[0].Y;
        float maxX = minX;
        float maxY = minY;

        for (int i = 1; i < points.Count; i++)
        {
            Vector2 p = points[i];
            if (p.X < minX) minX = p.X;
            if (p.X > maxX) maxX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.Y > maxY) maxY = p.Y;
        }

        return (new Vector2(minX, minY), new Vector2(maxX, maxY));
    }

    public static float ComputeBoundsSpan(IReadOnlyList<Vector2>? points)
    {
        if (points is null || points.Count < 2)
            return 0f;

        var (min, max) = ComputeBoundingBox(points);
        return Vector2.Distance(min, max);
    }

    public static float ComputeSmoothness(IReadOnlyList<Vector2>? points)
    {
        if (points is null || points.Count < 3)
            return 1f;

        double dotSum = 0.0;
        int valid = 0;
        for (int i = 1; i < points.Count - 1; i++)
        {
            Vector2 v1 = points[i] - points[i - 1];
            Vector2 v2 = points[i + 1] - points[i];
            float l1 = v1.Length();
            float l2 = v2.Length();
            if (l1 < 1e-4f || l2 < 1e-4f) continue;

            float dot = Math.Clamp(Vector2.Dot(v1 / l1, v2 / l2), -1f, 1f);
            dotSum += (dot + 1.0) * 0.5;
            valid++;
        }

        return valid > 0 ? (float)Math.Clamp(dotSum / valid, 0.0, 1.0) : 1f;
    }
}
