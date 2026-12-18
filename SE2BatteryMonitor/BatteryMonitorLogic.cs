using System.Globalization;
using System.Text.RegularExpressions;

namespace SE2BatteryMonitor;

internal enum BatteryChargeMode
{
    Auto,
    Charge,
    Discharge
}

internal readonly record struct BatteryReading(
    string Responsibility,
    double Stored,
    double Capacity,
    double Input,
    double MaxInput,
    double Output,
    double MaxOutput,
    BatteryChargeMode Mode);

internal readonly record struct BatteryModePlan(BatteryChargeMode[] Modes, double ChargeDemand);

internal readonly record struct BatteryMetrics(
    double Stored,
    double Capacity,
    double Input,
    double MaxInput,
    double Output,
    double MaxOutput,
    int BatteryCount,
    int AutoCount,
    int ChargeCount,
    int DischargeCount)
{
    public double StoragePercent => Percentage(Stored, Capacity);
    public double InputPercent => Percentage(Input, MaxInput);
    public double OutputPercent => Percentage(Output, MaxOutput);

    private static double Percentage(double value, double maximum) =>
        maximum > 0 ? Math.Round(value / maximum * 100, 2) : 0;
}

internal static class BatteryMonitorLogic
{
    private const string ResponsibilityTag = "[BatteryResponsibility]";
    private static readonly string[] LargerUnitPrefixes = { "M", "G", "T", "P", "E", "Z", "Y", "R", "Q" };
    private static readonly DurationUnit[] DurationUnits =
    {
        new("millennium", "millennia", TimeSpan.TicksPerDay * 365_000L),
        new("century", "centuries", TimeSpan.TicksPerDay * 36_500L),
        new("decade", "decades", TimeSpan.TicksPerDay * 3_650L),
        new("year", "years", TimeSpan.TicksPerDay * 365L),
        new("month", "months", TimeSpan.TicksPerDay * 30L),
        new("week", "weeks", TimeSpan.TicksPerDay * 7L),
        new("day", "days", TimeSpan.TicksPerDay),
        new("hour", "hours", TimeSpan.TicksPerHour),
        new("minute", "minutes", TimeSpan.TicksPerMinute),
        new("second", "seconds", TimeSpan.TicksPerSecond)
    };
    private static readonly Regex NumberAfterTag = new(
        @"^\s*:\s*([-+]?\d+(?:\.\d+)?)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly ThresholdRule[] ThresholdRules =
    {
        new("[OffWhenTotalCapacityFull]", Metric.Capacity, false, 98, true),
        new("[OffWhenTotalCapacityMoreThanEqualTo]", Metric.Capacity, false, null, true),
        new("[OffWhenTotalCapacityMoreThan]", Metric.Capacity, false, null, false),
        new("[OnWhenTotalCapacityFull]", Metric.Capacity, true, 98, true),
        new("[OnWhenTotalCapacityMoreThanEqualTo]", Metric.Capacity, true, null, true),
        new("[OnWhenTotalCapacityMoreThan]", Metric.Capacity, true, null, false),
        new("[OffWhenTotalInputFull]", Metric.Input, false, 98, true),
        new("[OffWhenTotalInputMoreThanEqualTo]", Metric.Input, false, null, true),
        new("[OffWhenTotalInputMoreThan]", Metric.Input, false, null, false),
        new("[OnWhenTotalInputFull]", Metric.Input, true, 98, true),
        new("[OnWhenTotalInputMoreThanEqualTo]", Metric.Input, true, null, true),
        new("[OnWhenTotalInputMoreThan]", Metric.Input, true, null, false),
        new("[OffWhenTotalOutputFull]", Metric.Output, false, 98, true),
        new("[OffWhenTotalOutputMoreThanEqualTo]", Metric.Output, false, null, true),
        new("[OffWhenTotalOutputMoreThan]", Metric.Output, false, null, false),
        new("[OnWhenTotalOutputFull]", Metric.Output, true, 98, true),
        new("[OnWhenTotalOutputMoreThanEqualTo]", Metric.Output, true, null, true),
        new("[OnWhenTotalOutputMoreThan]", Metric.Output, true, null, false)
    };
    private static readonly Dictionary<string, string> CanonicalTagNames = BuildCanonicalTagNames();
    private static readonly Regex BracketedTag = new(
        @"\[(?<name>[^]:]+)(?<value>:[^\]]*)?\]",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ConnectorRoleTag = new(
        @"\[(?:AutoRecharge|AutoDischarge)\]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static BatteryModePlan PlanBatteryModes(
        IReadOnlyList<BatteryReading> batteries,
        double requiredDischargePower,
        bool allowCharging)
    {
        var modes = Enumerable.Repeat(BatteryChargeMode.Auto, batteries.Count).ToArray();
        if (batteries.Count == 0)
            return new BatteryModePlan(modes, 0);

        var healthiestFirst = Enumerable.Range(0, batteries.Count)
            .OrderByDescending(index => batteries[index].Capacity > 0
                ? batteries[index].Stored / batteries[index].Capacity
                : 0)
            .ThenByDescending(index => batteries[index].Stored)
            .ToArray();

        var dischargePower = 0d;
        for (var rank = 1; rank < healthiestFirst.Length && dischargePower < requiredDischargePower; rank++)
        {
            var batteryIndex = healthiestFirst[rank];
            var battery = batteries[batteryIndex];
            if (battery.Stored <= 0 || battery.MaxOutput <= 0)
                continue;

            modes[batteryIndex] = BatteryChargeMode.Discharge;
            dischargePower += battery.MaxOutput;
        }

        var chargeDemand = 0d;
        if (allowCharging)
        {
            foreach (var batteryIndex in healthiestFirst
                .Skip(1)
                .Where(index => modes[index] != BatteryChargeMode.Discharge)
                .OrderBy(index => batteries[index].Capacity > 0
                    ? batteries[index].Stored / batteries[index].Capacity
                    : 0)
                .ThenBy(index => batteries[index].Stored))
            {
                modes[batteryIndex] = BatteryChargeMode.Charge;
                chargeDemand += Math.Max(batteries[batteryIndex].MaxInput, 0);
            }
        }

        return new BatteryModePlan(modes, chargeDemand);
    }

    public static BatteryMetrics Aggregate(IEnumerable<BatteryReading> batteries)
    {
        double stored = 0;
        double capacity = 0;
        double input = 0;
        double maxInput = 0;
        double output = 0;
        double maxOutput = 0;
        var batteryCount = 0;
        var autoCount = 0;
        var chargeCount = 0;
        var dischargeCount = 0;

        foreach (var battery in batteries)
        {
            stored += battery.Stored;
            capacity += battery.Capacity;
            input += battery.Input;
            maxInput += battery.MaxInput;
            output += battery.Output;
            maxOutput += battery.MaxOutput;
            batteryCount++;

            switch (battery.Mode)
            {
                case BatteryChargeMode.Auto:
                    autoCount++;
                    break;
                case BatteryChargeMode.Charge:
                    chargeCount++;
                    break;
                case BatteryChargeMode.Discharge:
                    dischargeCount++;
                    break;
            }
        }

        return new BatteryMetrics(
            stored,
            capacity,
            input,
            maxInput,
            output,
            maxOutput,
            batteryCount,
            autoCount,
            chargeCount,
            dischargeCount);
    }

    public static string ResponsibilityOf(string text)
    {
        if (!TryGetResponsibility(text, out var responsibility))
            return "Default";
        return responsibility;
    }

    public static bool TryGetResponsibility(string text, out string responsibility)
    {
        responsibility = "Default";
        var tagIndex = text.IndexOf(ResponsibilityTag, StringComparison.OrdinalIgnoreCase);
        if (tagIndex < 0)
            return false;

        var tagEnd = tagIndex + ResponsibilityTag.Length;
        var valueStart = text.IndexOf('[', tagEnd);
        if (valueStart < 0)
            return false;

        var valueEnd = text.IndexOf(']', valueStart + 1);
        if (valueEnd < 0)
            return false;

        var value = text[(valueStart + 1)..valueEnd].Trim();
        if (value.Length == 0)
            return false;

        responsibility = value;
        return true;
    }

    public static bool HasTag(string text, string tag) =>
        text.Contains(tag, StringComparison.OrdinalIgnoreCase);

    public static string UpdateConnectorRoleTag(string name, string roleTag)
    {
        var found = false;
        var updatedName = ConnectorRoleTag.Replace(name, match =>
        {
            if (found)
                return string.Empty;
            found = true;
            return roleTag;
        });
        return found ? updatedName : $"{name.TrimEnd()} {roleTag}";
    }

    public static string NormalizeTagCasing(string text) =>
        BracketedTag.Replace(text, match =>
        {
            var tagName = match.Groups["name"].Value;
            if (!CanonicalTagNames.TryGetValue(tagName, out var canonicalName))
                return match.Value;

            return $"[{canonicalName}{match.Groups["value"].Value}]";
        });

    private static Dictionary<string, string> BuildCanonicalTagNames()
    {
        var knownTags = new[]
        {
            ResponsibilityTag,
            "[BatteryIgnore]",
            "[BatteryMonitor]",
            "[AutoRecharge]",
            "[AutoDischarge]",
            "[BatteryMonitorStatus]",
            "[Status]",
            "[BatteryPower]",
            "[BatteryMaxPower]",
            "[BatteryInput]",
            "[BatteryMaxInput]",
            "[BatteryOutput]",
            "[BatteryMaxOutput]",
            "[BatterySummary]",
            "[BatteryStatus]",
            "[BatteryChargeSummary]",
            "[BatteryChargeStatus]"
        }.Concat(ThresholdRules.Select(rule => rule.Tag));

        return knownTags
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                tag => tag[1..^1],
                tag => tag[1..^1],
                StringComparer.OrdinalIgnoreCase);
    }

    public static bool TryGetNumberAfterTag(string text, string tag, out double value)
    {
        value = 0;
        var tagIndex = text.IndexOf(tag, StringComparison.OrdinalIgnoreCase);
        if (tagIndex < 0)
            return false;

        var suffix = text[(tagIndex + tag.Length)..];
        var match = NumberAfterTag.Match(suffix);
        return match.Success
            && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
    }

    public static bool TryGetDesiredEnabledState(
        string name,
        BatteryMetrics metrics,
        out bool enabled,
        out string invalidTag)
    {
        enabled = false;
        invalidTag = string.Empty;

        foreach (var rule in ThresholdRules)
        {
            if (!HasTag(name, rule.Tag))
                continue;

            var threshold = rule.DefaultThreshold ?? 0;
            if (rule.DefaultThreshold is null && !TryGetNumberAfterTag(name, rule.Tag, out threshold))
            {
                invalidTag = rule.Tag;
                return false;
            }

            var percentage = rule.Metric switch
            {
                Metric.Capacity => metrics.StoragePercent,
                Metric.Input => metrics.InputPercent,
                Metric.Output => metrics.OutputPercent,
                _ => 0
            };
            var passed = rule.GreaterThanOrEqual
                ? percentage >= threshold
                : percentage > threshold;
            enabled = passed == rule.EnableWhenPassed;
            return true;
        }

        return false;
    }

    public static string Summary(BatteryMetrics metrics, string responsibility)
    {
        return FormatSections(
            new[]
            {
                $"Power Available: {FormatEnergy(metrics.Stored)} ({Format(metrics.StoragePercent)}%)",
                $"Max Power: {FormatEnergy(metrics.Capacity)}"
            },
            new[]
            {
                $"Current Input: {FormatPower(metrics.Input)} ({Format(metrics.InputPercent)}%)",
                $"Max Input: {FormatPower(metrics.MaxInput)}"
            },
            new[]
            {
                $"Current Output: {FormatPower(metrics.Output)} ({Format(metrics.OutputPercent)}%)",
                $"Max Output: {FormatPower(metrics.MaxOutput)}"
            },
            new[]
            {
                $"Batteries: {metrics.BatteryCount} | Responsibility: {responsibility}"
            });
    }

    public static string ChargeSummary(BatteryMetrics metrics)
    {
        var chargePotential = PotentialDuration(metrics.Capacity, metrics.MaxInput);
        var dischargePotential = PotentialDuration(metrics.Capacity, metrics.MaxOutput);

        return FormatSections(
            new[]
            {
                $"Batteries in Auto Mode: {metrics.AutoCount}",
                $"Batteries in Charge Mode: {metrics.ChargeCount}",
                $"Batteries in Discharge Mode: {metrics.DischargeCount}"
            },
            new[] { ChargeStatus(metrics) },
            new[]
            {
                "Potential Throughput:",
                $"Full Charge: {chargePotential}",
                $"Full Discharge: {dischargePotential}"
            });
    }

    public static string DisplayValue(string tag, BatteryMetrics metrics, string responsibility)
    {
        return tag switch
        {
            "[BatteryPower]" => $"Power Available: {FormatEnergy(metrics.Stored)} ({Format(metrics.StoragePercent)}%)",
            "[BatteryMaxPower]" => $"Max Power: {FormatEnergy(metrics.Capacity)}",
            "[BatteryInput]" => $"Current Input: {FormatPower(metrics.Input)} ({Format(metrics.InputPercent)}%)",
            "[BatteryMaxInput]" => $"Max Input: {FormatPower(metrics.MaxInput)}",
            "[BatteryOutput]" => $"Current Output: {FormatPower(metrics.Output)} ({Format(metrics.OutputPercent)}%)",
            "[BatteryMaxOutput]" => $"Max Output: {FormatPower(metrics.MaxOutput)}",
            "[BatterySummary]" or "[BatteryStatus]" => Summary(metrics, responsibility),
            "[BatteryChargeSummary]" or "[BatteryChargeStatus]" => ChargeSummary(metrics),
            _ => string.Empty
        };
    }

    private static string ChargeStatus(BatteryMetrics metrics)
    {
        var netFlow = metrics.Input - metrics.Output;
        if (Math.Abs(netFlow) < 0.000001)
            return "Stable Charge";

        var isCharging = netFlow > 0;
        var energyRemaining = isCharging
            ? metrics.Capacity - metrics.Stored
            : metrics.Stored;
        if (energyRemaining <= 0)
            return isCharging ? "Fully Charged" : "Fully Discharged";

        var seconds = energyRemaining / Math.Abs(netFlow) * 3600;
        if (!double.IsFinite(seconds) || seconds <= 0)
            return "Stable Charge";

        return $"{(isCharging ? "Full Charge" : "Full Discharge")} in: {FormatDuration(seconds)}";
    }

    private static string FormatDuration(double seconds)
    {
        var duration = TimeSpan.FromSeconds(Math.Min(Math.Max(seconds, 0), TimeSpan.MaxValue.TotalSeconds));
        var remainingTicks = duration.Ticks;
        var firstUnitIndex = -1;
        var parts = new List<string>(2);

        for (var index = 0; index < DurationUnits.Length; index++)
        {
            var unit = DurationUnits[index];
            var count = remainingTicks / unit.Ticks;
            if (count == 0)
                continue;

            parts.Add(FormatDurationUnit(count, unit));
            remainingTicks %= unit.Ticks;
            firstUnitIndex = index;
            break;
        }

        if (firstUnitIndex < 0)
            return seconds > 0 ? "1 second" : "0 seconds";

        for (var index = firstUnitIndex + 1; index < DurationUnits.Length; index++)
        {
            var unit = DurationUnits[index];
            var count = remainingTicks / unit.Ticks;
            if (count == 0)
                continue;

            parts.Add(FormatDurationUnit(count, unit));
            break;
        }

        return string.Join(" and ", parts);
    }

    private static string FormatDurationUnit(long count, DurationUnit unit) =>
        $"{count} {(count == 1 ? unit.Singular : unit.Plural)}";

    private static string PotentialDuration(double capacity, double rate)
    {
        if (rate <= 0)
            return "N/A";

        var seconds = capacity / rate * 3600;
        if (!double.IsFinite(seconds) || seconds < 0)
            return "N/A";

        return $"{FormatDuration(seconds)} @ {FormatPower(rate)}";
    }

    private static string FormatSections(params string[][] sections) =>
        string.Join("\n\n---\n\n", sections.Select(section => string.Join("  \n", section)));

    private static string FormatEnergy(double kilowattHours) => FormatWithSiPrefix(kilowattHours, "Wh");

    private static string FormatPower(double kilowatts) => FormatWithSiPrefix(kilowatts, "W");

    private static string FormatWithSiPrefix(double kiloUnits, string unit)
    {
        var value = kiloUnits;
        var prefix = "k";
        if (Math.Abs(value) < 1)
        {
            value *= 1000;
            prefix = string.Empty;
        }
        else
        {
            foreach (var largerPrefix in LargerUnitPrefixes)
            {
                if (Math.Round(Math.Abs(value), 2) < 1000)
                    break;

                value /= 1000;
                prefix = largerPrefix;
            }
        }

        return $"{Format(value)} {prefix}{unit}";
    }

    private static string Format(double value) => value.ToString("0.##", CultureInfo.CurrentCulture);

    private enum Metric
    {
        Capacity,
        Input,
        Output
    }

    private readonly record struct DurationUnit(string Singular, string Plural, long Ticks);

    private readonly record struct ThresholdRule(
        string Tag,
        Metric Metric,
        bool EnableWhenPassed,
        double? DefaultThreshold,
        bool GreaterThanOrEqual);
}
