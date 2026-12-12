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

    public static bool TryGetScreenIndex(string text, string tag, out int index)
    {
        index = -1;
        if (!TryGetNumberAfterTag(text, tag, out var value)
            || value < 0
            || value > int.MaxValue
            || value != Math.Truncate(value))
        {
            return false;
        }

        index = (int)value;
        return true;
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
        return string.Join(Environment.NewLine, new[]
        {
            "-------------------------------------------------------------",
            $"Power Available: {Format(metrics.Stored)} kWh ({Format(metrics.StoragePercent)}%)",
            $"Max Power: {Format(metrics.Capacity)} kWh",
            "-------------------------------------------------------------",
            $"Current Input: {Format(metrics.Input)} kW ({Format(metrics.InputPercent)}%)",
            $"Max Input: {Format(metrics.MaxInput)} kW",
            "-------------------------------------------------------------",
            $"Current Output: {Format(metrics.Output)} kW ({Format(metrics.OutputPercent)}%)",
            $"Max Output: {Format(metrics.MaxOutput)} kW",
            "-------------------------------------------------------------",
            $"Batteries: {metrics.BatteryCount} | Responsibility: {responsibility}",
            "-------------------------------------------------------------"
        });
    }

    public static string ChargeSummary(BatteryMetrics metrics)
    {
        var chargePotential = PotentialMinutes(metrics.Capacity, metrics.MaxInput);
        var dischargePotential = PotentialMinutes(metrics.Capacity, metrics.MaxOutput);

        return string.Join(Environment.NewLine, new[]
        {
            "-------------------------------------------------------------",
            $"Batteries in Auto Mode: {metrics.AutoCount}",
            $"Batteries in Charge Mode: {metrics.ChargeCount}",
            $"Batteries in Discharge Mode: {metrics.DischargeCount}",
            "-------------------------------------------------------------",
            ChargeStatus(metrics),
            "-------------------------------------------------------------",
            "Potential Throughput:",
            $"Full Charge: {chargePotential}",
            $"Full Discharge: {dischargePotential}",
            "-------------------------------------------------------------"
        });
    }

    public static string DisplayValue(string tag, BatteryMetrics metrics, string responsibility)
    {
        return tag switch
        {
            "[BatteryPower]" => $"Power Available: {Format(metrics.Stored)} kWh ({Format(metrics.StoragePercent)}%)",
            "[BatteryMaxPower]" => $"Max Power: {Format(metrics.Capacity)} kWh",
            "[BatteryInput]" => $"Current Input: {Format(metrics.Input)} kW ({Format(metrics.InputPercent)}%)",
            "[BatteryMaxInput]" => $"Max Input: {Format(metrics.MaxInput)} kW",
            "[BatteryOutput]" => $"Current Output: {Format(metrics.Output)} kW ({Format(metrics.OutputPercent)}%)",
            "[BatteryMaxOutput]" => $"Max Output: {Format(metrics.MaxOutput)} kW",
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

        var duration = TimeSpan.FromSeconds(Math.Min(seconds, TimeSpan.MaxValue.TotalSeconds));
        var parts = new List<string>();
        if (duration.Days > 0)
            parts.Add($"{duration.Days} day{(duration.Days == 1 ? string.Empty : "s")}");
        if (duration.Hours > 0)
            parts.Add($"{duration.Hours} hour{(duration.Hours == 1 ? string.Empty : "s")}");
        if (duration.Minutes > 0)
            parts.Add($"{duration.Minutes} minute{(duration.Minutes == 1 ? string.Empty : "s")}");
        if (parts.Count == 0)
            parts.Add($"{Math.Max(1, duration.Seconds)} seconds");

        return $"{(isCharging ? "Full Charge" : "Full Discharge")} in: {string.Join(" ", parts)}";
    }

    private static string PotentialMinutes(double capacity, double rate) =>
        rate > 0 ? $"{Format(capacity / rate * 60)} mins @ {Format(rate)} kW" : "N/A";

    private static string Format(double value) => value.ToString("0.##", CultureInfo.CurrentCulture);

    private enum Metric
    {
        Capacity,
        Input,
        Output
    }

    private readonly record struct ThresholdRule(
        string Tag,
        Metric Metric,
        bool EnableWhenPassed,
        double? DefaultThreshold,
        bool GreaterThanOrEqual);
}
