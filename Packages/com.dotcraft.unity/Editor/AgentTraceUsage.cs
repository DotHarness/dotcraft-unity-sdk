#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;

namespace DotCraft.UnitySdk.Editor;

internal sealed class AgentTraceUsage
{
    private int _attempts;
    private int _priced;
    private decimal _cost;
    private bool _missingCachePair;

    internal long? Input { get; private set; }
    internal long? Output { get; private set; }
    internal long? Cached { get; private set; }
    internal long? CacheWrite { get; private set; }
    internal long? ReasoningOutput { get; private set; }
    internal bool AnyEstimated { get; private set; }
    internal bool CostIncomplete { get; set; }

    internal bool HasTokens => Input is not null || Output is not null || Cached is not null ||
        CacheWrite is not null || ReasoningOutput is not null;
    internal bool HasUsage => HasTokens || CostUsd is not null;

    internal decimal? CostUsd => !CostIncomplete && _attempts > 0 && _priced == _attempts ? _cost : null;

    internal double? CacheHitRate => !_missingCachePair && Cached is { } cached && Input is > 0
        ? cached / (double)Input.Value : null;

    internal static AgentTraceUsage? Of(AgentModelDiagnostic model)
    {
        var usage = new AgentTraceUsage();
        usage.Add(model);
        return usage.HasUsage ? usage : null;
    }

    internal void Add(AgentModelDiagnostic model)
    {
        _attempts++;
        if (model.Usage is { } usage)
        {
            Input = Sum(Input, usage.InputTokens);
            Output = Sum(Output, usage.OutputTokens);
            Cached = Sum(Cached, usage.CachedInputTokens);
            CacheWrite = Sum(CacheWrite, usage.CacheWriteInputTokens);
            ReasoningOutput = Sum(ReasoningOutput, usage.ReasoningOutputTokens);
            _missingCachePair |= usage.InputTokens.HasValue != usage.CachedInputTokens.HasValue;
        }

        if (model.Cost is { } cost)
        {
            _priced++;
            _cost += cost.Usd;
            AnyEstimated |= !cost.ReportedByProvider;
        }
    }

    private static long? Sum(long? total, long? amount) => amount is { } value ? (total ?? 0) + value : total;

    internal string Summary()
    {
        var parts = new List<string>(4);
        if (Input is { } input && Output is { } output)
            parts.Add($"{Count(input)} in / {Count(output)} out");
        else if (Input is { } inputOnly)
            parts.Add($"{Count(inputOnly)} in");
        else if (Output is { } outputOnly)
            parts.Add($"{Count(outputOnly)} out");
        if (CacheHitRate is { } rate)
            parts.Add($"{Percent(rate)} cached");
        else if (Cached is { } cached)
            parts.Add($"{Count(cached)} cached");
        if (CostUsd is { } cost)
            parts.Add(AnyEstimated ? $"est. {Usd(cost)}" : Usd(cost));
        return string.Join(" · ", parts);
    }

    internal void AddFields(List<(string, string)> fields)
    {
        AddCount("Input tokens", Input);
        if (CacheHitRate is { } rate)
            fields.Add(("Cache hit", $"{Percent(rate, 1)} · {Count(Cached!.Value)} cached"));
        else
            AddCount("Cached input", Cached);
        AddCount("Cache write", CacheWrite);
        AddCount("Output tokens", Output);
        AddCount("Reasoning output", ReasoningOutput);
        if (CostUsd is { } cost)
            fields.Add(("Cost", $"{Usd(cost, precise: true)} · {(AnyEstimated ? "estimated" : "reported by provider")}"));

        void AddCount(string label, long? count)
        {
            if (count is { } value)
                fields.Add((label, value.ToString("N0", CultureInfo.CurrentCulture)));
        }
    }

    internal static string Count(long value) => value switch
    {
        >= 1_000_000 => (value / 1_000_000d).ToString("0.0", CultureInfo.InvariantCulture) + "M",
        >= 10_000 => (value / 1_000d).ToString("0.0", CultureInfo.InvariantCulture) + "K",
        _ => value.ToString("N0", CultureInfo.InvariantCulture),
    };

    internal static string Percent(double rate, int digits = 0) =>
        (rate * 100).ToString(digits == 0 ? "0" : "0.0", CultureInfo.InvariantCulture) + "%";

    // Game requests often cost fractions of a cent, so small amounts keep significant digits instead of cents.
    internal static string Usd(decimal value, bool precise = false)
    {
        if (value <= 0)
            return "$0";
        if (value >= 0.01m && !precise)
            return "$" + value.ToString("0.00", CultureInfo.InvariantCulture);

        int significant = precise ? 3 : 2;
        int decimals = Math.Clamp(significant - 1 - (int)Math.Floor(Math.Log10((double)value)), 2, 10);
        return "$" + Math.Round(value, decimals).ToString("0.##########", CultureInfo.InvariantCulture);
    }
}
