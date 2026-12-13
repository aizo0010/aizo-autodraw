using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Threading.Tasks;

namespace AizoAutoDraw.Core.Humanize;

public static class BrushToolHelper
{
    public static string FormatBrushSize(double value, double min, double max, int decimals)
    {
        double lo = Math.Min(min, max);
        double hi = Math.Max(min, max);
        double clamped = Math.Clamp(value, lo, hi);
        int dec = Math.Clamp(decimals, 0, 2);

        return dec switch
        {
            0 => Math.Round(clamped).ToString("0", CultureInfo.InvariantCulture),
            1 => clamped.ToString("0.0", CultureInfo.InvariantCulture),
            _ => clamped.ToString("0.00", CultureInfo.InvariantCulture)
        };
    }

    public static string FormatTransparency(
        int canonicalTransparencyPct,
        OpacityMode mode,
        int maxTransparencyPct,
        bool appendPercent)
    {
        int maxT = Math.Clamp(maxTransparencyPct, 0, 95);
        int t = Math.Clamp(canonicalTransparencyPct, 0, maxT);
        int outputVal = mode == OpacityMode.Opacity100To5 ? (100 - t) : t;
        string num = outputVal.ToString(CultureInfo.InvariantCulture);
        return appendPercent ? num + "%" : num;
    }

    public static List<MacroAction> BuildNumericBoxMacro(Vector2 boxPos, string valueText) =>
        new()
        {
            new MacroAction { Type = MacroActionType.LeftClick, Position = boxPos, DelayMs = 100 },
            new MacroAction { Type = MacroActionType.LeftClick, Position = boxPos, DelayMs = 80 },
            new MacroAction { Type = MacroActionType.KeyDown, Text = "VcLeftControl", DelayMs = 30 },
            new MacroAction { Type = MacroActionType.KeyDown, Text = "VcA", DelayMs = 30 },
            new MacroAction { Type = MacroActionType.KeyUp, Text = "VcA", DelayMs = 20 },
            new MacroAction { Type = MacroActionType.KeyUp, Text = "VcLeftControl", DelayMs = 30 },
            new MacroAction { Type = MacroActionType.KeyDown, Text = "VcBackspace", DelayMs = 30 },
            new MacroAction { Type = MacroActionType.KeyUp, Text = "VcBackspace", DelayMs = 50 },
            new MacroAction { Type = MacroActionType.WriteText, Text = valueText, DelayMs = 70 },
            new MacroAction { Type = MacroActionType.KeyDown, Text = "VcEnter", DelayMs = 35 },
            new MacroAction { Type = MacroActionType.KeyUp, Text = "VcEnter", DelayMs = 100 }
        };

    public static (double Size, int TransparencyPct) ResolveTierBrushTargets(StrokeTier tier, DrawSettings settings)
    {
        settings ??= new DrawSettings();
        return tier switch
        {
            StrokeTier.Gesture => (settings.TierSizeGesture, settings.TierTranspGesture),
            StrokeTier.MacroStructure => (settings.TierSizeMacro, settings.TierTranspMacro),
            StrokeTier.SecondaryRegion => (settings.TierSizeSecondary, settings.TierTranspSecondary),
            StrokeTier.MicroDetail => (settings.TierSizeMicro, settings.TierTranspMicro),
            StrokeTier.MarkerFill => (settings.TierSizeMarkerFill, settings.TierTranspMarkerFill),
            StrokeTier.CrossHatch => (settings.TierSizeCrossHatch, settings.TierTranspCrossHatch),
            _ => (settings.TierSizeSecondary, settings.TierTranspSecondary)
        };
    }

    public static void AssignBrushTargets(IReadOnlyList<HumanStroke>? strokes, DrawSettings settings)
    {
        if (strokes is null || strokes.Count == 0)
            return;

        settings ??= new DrawSettings();
        for (int i = 0; i < strokes.Count; i++)
        {
            var hs = strokes[i];
            if (hs is null) continue;
            var (defaultSize, defaultTransp) = ResolveTierBrushTargets(hs.Tier, settings);
            hs.TargetBrushSize ??= defaultSize;
            hs.TargetTransparencyPct ??= defaultTransp;
        }
    }

    public static (int BrushSwitches, int SizeSwitches, int TranspSwitches) CountPlanBrushSwitches(
        IReadOnlyList<HumanStroke>? strokes,
        DrawSettings settings,
        BrushToolState? state = null)
    {
        if (strokes is null || strokes.Count == 0 || settings is null)
            return (0, 0, 0);

        bool doSize = settings.AutoBrushSizeEnabled && settings.SizeBoxPosition.HasValue;
        bool doTransp = settings.AutoTransparencyEnabled && settings.TransparencyBoxPosition.HasValue;
        if (!doSize && !doTransp)
            return (0, 0, 0);

        var sim = state ?? new BrushToolState();
        int brushOps = 0;
        int sizeOps = 0;
        int transpOps = 0;

        for (int i = 0; i < strokes.Count; i++)
        {
            var hs = strokes[i];
            if (hs?.Points is null || hs.Points.Count == 0) continue;

            var (fallbackSize, fallbackTransp) = ResolveTierBrushTargets(hs.Tier, settings);
            double sizeVal = hs.TargetBrushSize ?? fallbackSize;
            int transpVal = hs.TargetTransparencyPct ?? fallbackTransp;

            bool needSize = false;
            string? nextSizeText = null;
            if (doSize)
            {
                nextSizeText = FormatBrushSize(sizeVal, settings.BrushSizeMin, settings.BrushSizeMax, settings.BrushSizeDecimals);
                needSize = !string.Equals(sim.LastSizeText, nextSizeText, StringComparison.Ordinal);
            }

            bool needTransp = false;
            string? nextTranspText = null;
            if (doTransp)
            {
                nextTranspText = FormatTransparency(transpVal, settings.OpacityInputMode, settings.MaxTransparencyPct, settings.AppendPercentToTransparency);
                needTransp = !string.Equals(sim.LastTranspText, nextTranspText, StringComparison.Ordinal);
            }

            if (needSize || needTransp)
            {
                brushOps++;
                if (needSize)
                {
                    sim.LastSizeText = nextSizeText;
                    sim.SizeSwitchCount++;
                    sizeOps++;
                }
                if (needTransp)
                {
                    sim.LastTranspText = nextTranspText;
                    sim.TranspSwitchCount++;
                    transpOps++;
                }
            }
        }

        return (brushOps, sizeOps, transpOps);
    }

    public static async Task<bool> ExecuteNumericBoxSwitchAsync(
        Vector2 boxPos,
        string valueText,
        int switchDelayMs,
        bool isHumanize,
        double strength,
        Random? rng,
        Func<bool>? shouldStop = null,
        Func<bool>? isPaused = null)
    {
        var steps = BuildNumericBoxMacro(boxPos, valueText);
        var rand = isHumanize ? (rng ?? Random.Shared) : null;

        for (int i = 0; i < steps.Count; i++)
        {
            if (shouldStop is not null && shouldStop())
                return false;

            while (isPaused is not null && isPaused())
            {
                if (shouldStop is not null && shouldStop())
                    return false;
                await NativeInput.WaitMs(50);
            }

            var step = steps[i];
            await step.ExecuteAsync(humanize: isHumanize, humanizeStrength: strength, rng: rand);
            double stepDelay = Math.Max(15, step.DelayMs);
            if (isHumanize && rand is not null)
                stepDelay = Math.Max(15.0, stepDelay * (0.88 + rand.NextDouble() * 0.30));
            await NativeInput.WaitMs(stepDelay);
        }

        if (shouldStop is not null && shouldStop())
            return false;

        int clampedDelay = Math.Clamp(switchDelayMs, 50, 1500);
        double settle = isHumanize && rand is not null
            ? Math.Max(40.0, clampedDelay * (0.90 + rand.NextDouble() * 0.35))
            : clampedDelay;
        await NativeInput.WaitMs(settle);
        return true;
    }

    public static async Task<bool> ExecuteBrushSwitchAsync(
        double? targetSize,
        int? targetTransparencyPct,
        DrawSettings settings,
        BrushToolState state,
        bool isHumanize,
        double strength,
        Random? rng,
        Func<bool>? shouldStop = null,
        Func<bool>? isPaused = null,
        Action<string>? onStatus = null,
        string? statusPrefix = null)
    {
        if (settings is null || state is null)
            return false;

        bool doSize = settings.AutoBrushSizeEnabled && settings.SizeBoxPosition.HasValue && targetSize.HasValue;
        bool doTransp = settings.AutoTransparencyEnabled && settings.TransparencyBoxPosition.HasValue && targetTransparencyPct.HasValue;
        if (!doSize && !doTransp)
            return false;

        string? sizeText = doSize
            ? FormatBrushSize(targetSize!.Value, settings.BrushSizeMin, settings.BrushSizeMax, settings.BrushSizeDecimals)
            : null;
        string? transpText = doTransp
            ? FormatTransparency(targetTransparencyPct!.Value, settings.OpacityInputMode, settings.MaxTransparencyPct, settings.AppendPercentToTransparency)
            : null;

        bool needSize = doSize && !string.Equals(state.LastSizeText, sizeText, StringComparison.Ordinal);
        bool needTransp = doTransp && !string.Equals(state.LastTranspText, transpText, StringComparison.Ordinal);
        if (!needSize && !needTransp)
            return false;

        string sizePart = sizeText is not null ? sizeText : (state.LastSizeText ?? "-");
        string transpLabel = settings.OpacityInputMode == OpacityMode.Opacity100To5 ? "op" : "tr";
        string transpPart = transpText is not null ? $"{transpText}{(settings.AppendPercentToTransparency ? "" : "%")}" : "-";
        onStatus?.Invoke($"{statusPrefix ?? ""}Switching brush: {sizePart} · {transpPart} ({transpLabel})");

        bool switchedAny = false;
        int delayMs = Math.Clamp(settings.BrushSwitchDelayMs, 50, 1500);

        if (needSize)
        {
            bool ok = await ExecuteNumericBoxSwitchAsync(
                settings.SizeBoxPosition!.Value,
                sizeText!,
                delayMs,
                isHumanize,
                strength,
                rng,
                shouldStop,
                isPaused);
            if (!ok) return switchedAny;
            state.LastSizeText = sizeText;
            state.SizeSwitchCount++;
            switchedAny = true;
        }

        if (needTransp)
        {
            bool ok = await ExecuteNumericBoxSwitchAsync(
                settings.TransparencyBoxPosition!.Value,
                transpText!,
                delayMs,
                isHumanize,
                strength,
                rng,
                shouldStop,
                isPaused);
            if (!ok) return switchedAny;
            state.LastTranspText = transpText;
            state.TranspSwitchCount++;
            switchedAny = true;
        }

        return switchedAny;
    }
}
