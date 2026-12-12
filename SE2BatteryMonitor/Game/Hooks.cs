using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Lcd;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.Library.Localization;
using SE2Core;

namespace SE2BatteryMonitor.Game;

[FeatureDeclarations]
internal static class Hooks
{
    private const string BatteryIgnoreTag = "[BatteryIgnore]";
    private const string BatteryMonitorTag = "[BatteryMonitor]";
    private const string AutoRechargeTag = "[AutoRecharge]";
    private const string AutoDischargeTag = "[AutoDischarge]";
    private const string ElectricityResourceName = "ResourceElectricity";
    private const string BatteryNameSuffix = " [Status:";
    private static readonly string[] DisplayTags =
    {
        "[BatteryStatus]",
        "[BatterySummary]",
        "[BatteryChargeSummary]",
        "[BatteryChargeStatus]",
        "[BatteryPower]",
        "[BatteryMaxPower]",
        "[BatteryInput]",
        "[BatteryMaxInput]",
        "[BatteryOutput]",
        "[BatteryMaxOutput]"
    };
    private static readonly Regex BatteryNameSuffixPattern = new(
        @"\s*\[(?:BatteryMonitorStatus|Status):[^\]]*\]|\s+\(\s*\d+(?:\.\d+)?%\s*\)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly HashSet<string> InvalidThresholdWarnings = new(StringComparer.OrdinalIgnoreCase);
    private static bool _slowScanWarning;
    private static bool _loggedFirstScan;

    public static Feature Main = null!;

    public static void Declare()
    {
        Main = Feature.Define("Battery monitor", _ => { });
    }

    public static void Tick() => Main.Run(Scan);

    private static void Scan()
    {
        var session = Sessions.Server;
        if (session is null)
            return;

        var stopwatch = Stopwatch.StartNew();
        var grids = new List<GridState>();
        foreach (var gridEntity in session.GetEntitiesOfType<CubeGridComponent>())
        {
            var grid = gridEntity.TryGet<CubeGridComponent>();
            if (grid is null || grid.GridClosing)
                continue;

            var state = new GridState(grid);
            grid.VisitAllBlocksWithComponent<CubeBlockComponent>(
                block => CollectBlock(state, block),
                includeSubgrids: false);
            grids.Add(state);
        }

        ResolveConnections(grids);
        foreach (var grid in grids)
            grid.AggregateBatteries();

        ManageAutomaticRecharge(grids);
        ManageAutomaticDischarge(grids);
        UpdateThresholdDevices(grids);
        UpdateBatteryNames(grids);
        UpdateLcdDisplays(grids);

        stopwatch.Stop();
        if (stopwatch.Elapsed.TotalMilliseconds > 8)
        {
            if (!_slowScanWarning)
                Log.Write($"Battery scan took {stopwatch.Elapsed.TotalMilliseconds:0.##} ms; the engine-thread work budget is about 8 ms.");
            _slowScanWarning = true;
        }
        else
        {
            _slowScanWarning = false;
        }

        if (!_loggedFirstScan)
        {
            _loggedFirstScan = true;
            Log.Write($"Initial scan found {grids.Count} active grids and {grids.Sum(grid => grid.Batteries.Count)} battery resource containers.");
        }
    }

    private static void CollectBlock(GridState state, CubeBlockComponent block)
    {
        var entity = block.Entity;
        var functional = entity.TryGet<FunctionalBlockComponent>();
        var name = functional?.DisplayName.ToString() ?? string.Empty;
        var container = entity.TryGet<ResourceContainerComponent>();
        if (BatteryMonitorLogic.HasTag(name, BatteryIgnoreTag))
        {
            if (container is not null && IsElectricity(container))
                RemoveBatteryStatus(functional);
            return;
        }

        if (container is not null && IsElectricity(container))
        {
            var data = container.ResourceEntity.GetReadPtr<ResourceContainerComponent.ResourceContainerData>();
            var definition = data.Definition.Value;
            var flow = (double)container.CurrentChargeFlowRate;
            state.Batteries.Add(new BatteryDevice(
                container,
                functional,
                name,
                BatteryMonitorLogic.ResponsibilityOf(name),
                (double)container.CurrentChargeValue,
                (double)container.MaxChargeValue,
                (double)definition.MaxChargingRate,
                (double)definition.MaxDischargeRate,
                flow));
        }

        var connector = entity.TryGet<ConnectorComponent>();
        if (connector is not null)
            state.Connectors.Add(connector);

        var lcd = entity.TryGet<LcdMultiPanelComponent>();
        if (lcd is not null)
            state.Displays.Add(new DisplayDevice(lcd, functional, name));

        if (functional is null || container is not null || connector is not null)
            return;

        var powerable = entity.TryGet<PowerableBlockComponent>();
        if (powerable is not null)
            state.PowerableBlocks.Add(new PowerableDevice(powerable, name, BatteryMonitorLogic.ResponsibilityOf(name)));
    }

    private static bool IsElectricity(ResourceContainerComponent container)
    {
        var resourceName = container.ResourceType.Name.ToString();
        return resourceName.Equals(ElectricityResourceName, StringComparison.OrdinalIgnoreCase)
            || resourceName.Equals("Electricity", StringComparison.OrdinalIgnoreCase);
    }

    private static void ResolveConnections(List<GridState> grids)
    {
        foreach (var state in grids)
        {
            foreach (var connector in state.Connectors)
            {
                if (!connector.IsConnected || connector.ConnectedEntity is null)
                    continue;

                var connectedGrid = connector.GetConnectedRoot().TryGet<CubeGridComponent>();
                if (connectedGrid is null || ReferenceEquals(connectedGrid, state.Grid))
                    continue;

                var connectedState = grids.FirstOrDefault(candidate => ReferenceEquals(candidate.Grid, connectedGrid));
                if (connectedState is not null && !state.ConnectedGrids.Contains(connectedState))
                    state.ConnectedGrids.Add(connectedState);
            }
        }
    }

    private static void ManageAutomaticRecharge(List<GridState> grids)
    {
        foreach (var grid in grids)
        {
            if (!grid.AutoRecharge)
                continue;

            var batteries = grid.Batteries
                .Where(battery => SameResponsibility(battery.Responsibility, grid.Responsibility))
                .OrderByDescending(battery => battery.Capacity > 0 ? battery.Stored / battery.Capacity : 0)
                .ToList();
            var connected = grid.ConnectedGrids.Count > 0;
            var hasCapacity = grid.GetMetrics(grid.Responsibility).Stored < grid.GetMetrics(grid.Responsibility).Capacity;

            grid.ChargeDemand = 0;
            for (var index = 0; index < batteries.Count; index++)
            {
                var mode = connected && hasCapacity && index > 0
                    ? ContainerMode.Charge
                    : ContainerMode.Auto;
                SetBatteryMode(batteries[index], mode);
                if (mode == ContainerMode.Charge)
                    grid.ChargeDemand += batteries[index].MaxInput;
            }
        }
    }

    private static void ManageAutomaticDischarge(List<GridState> grids)
    {
        foreach (var grid in grids)
        {
            if (!grid.AutoDischarge || grid.AutoRecharge)
                continue;

            var requiredPower = grid.ConnectedGrids
                .Where(connected => connected.AutoRecharge && !connected.AutoDischarge)
                .Sum(connected => connected.ChargeDemand);
            var batteries = grid.Batteries
                .Where(battery => SameResponsibility(battery.Responsibility, grid.Responsibility))
                .OrderByDescending(battery => battery.Stored)
                .ToList();
            var reserveLimit = batteries.Count / 2;
            var providedPower = 0d;

            for (var index = 0; index < batteries.Count; index++)
            {
                var shouldDischarge = index < reserveLimit && providedPower < requiredPower;
                var mode = shouldDischarge ? ContainerMode.Discharge : ContainerMode.Auto;
                SetBatteryMode(batteries[index], mode);
                if (shouldDischarge)
                    providedPower += batteries[index].MaxOutput;
            }
        }
    }

    private static void UpdateThresholdDevices(IEnumerable<GridState> grids)
    {
        foreach (var grid in grids)
        {
            foreach (var device in grid.PowerableBlocks)
            {
                if (!BatteryMonitorLogic.HasTag(device.Name, BatteryMonitorTag)
                    || BatteryMonitorLogic.HasTag(device.Name, BatteryIgnoreTag))
                {
                    continue;
                }

                var metrics = grid.GetMetrics(device.Responsibility);
                if (!BatteryMonitorLogic.TryGetDesiredEnabledState(device.Name, metrics, out var enabled, out var invalidTag))
                {
                    if (invalidTag.Length > 0)
                    {
                        var warningKey = $"{device.Name}|{invalidTag}";
                        if (InvalidThresholdWarnings.Add(warningKey))
                            Log.Write($"Invalid numeric threshold for {invalidTag} on block '{device.Name}'.");
                    }
                    continue;
                }

                if (device.Block.Enabled != enabled)
                    device.Block.Enabled = enabled;
            }
        }
    }

    private static void UpdateBatteryNames(IEnumerable<GridState> grids)
    {
        foreach (var battery in grids.SelectMany(grid => grid.Batteries))
        {
            if (battery.Functional is null)
                continue;

            var rawName = battery.Functional.DisplayName.RawText ?? string.Empty;
            var baseName = BatteryNameSuffixPattern.Replace(rawName, string.Empty).TrimEnd();
            var percentage = battery.Capacity > 0
                ? (battery.Stored / battery.Capacity * 100).ToString("0.##", CultureInfo.CurrentCulture)
                : "0";
            var updatedName = $"{baseName}{BatteryNameSuffix}{percentage}%]";
            if (!string.Equals(rawName, updatedName, StringComparison.Ordinal))
                battery.Functional.DisplayName = new LocalizableText(updatedName);
        }
    }

    private static void RemoveBatteryStatus(FunctionalBlockComponent? functional)
    {
        if (functional is null)
            return;

        var rawName = functional.DisplayName.RawText ?? string.Empty;
        var updatedName = BatteryNameSuffixPattern.Replace(rawName, string.Empty).TrimEnd();
        if (!string.Equals(rawName, updatedName, StringComparison.Ordinal))
            functional.DisplayName = new LocalizableText(updatedName);
    }

    private static void UpdateLcdDisplays(IEnumerable<GridState> grids)
    {
        foreach (var grid in grids)
        {
            foreach (var display in grid.Displays)
            {
                if (BatteryMonitorLogic.HasTag(display.BlockName, BatteryIgnoreTag))
                    continue;

                var surfaceCount = display.Lcd.SurfaceCount;
                for (var surfaceIndex = 0; surfaceIndex < surfaceCount; surfaceIndex++)
                {
                    var surfaceName = display.Lcd.GetSurfaceEffectiveDisplayName(surfaceIndex);
                    if (BatteryMonitorLogic.HasTag(surfaceName, BatteryIgnoreTag))
                        continue;

                    var displayTag = FindDisplayTag(surfaceName);
                    if (displayTag is null)
                        continue;

                    var responsibility = BatteryMonitorLogic.HasTag(surfaceName, "[BatteryResponsibility]")
                        ? BatteryMonitorLogic.ResponsibilityOf(surfaceName)
                        : display.Responsibility;
                    var metrics = grid.GetMetrics(responsibility);
                    var text = BatteryMonitorLogic.DisplayValue(displayTag, metrics, responsibility);
                    if (!string.Equals(display.Lcd.GetSurfaceState(surfaceIndex).Text, text, StringComparison.Ordinal))
                        display.Lcd.SetSurfaceText(surfaceIndex, text);
                }
            }
        }
    }

    private static string? FindDisplayTag(string name) =>
        DisplayTags.FirstOrDefault(tag => BatteryMonitorLogic.HasTag(name, tag));

    private static void SetBatteryMode(BatteryDevice battery, ContainerMode mode)
    {
        if (battery.Container.Mode != mode)
            battery.Container.Mode = mode;
    }

    private static bool SameResponsibility(string first, string second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private sealed class GridState
    {
        public GridState(CubeGridComponent grid)
        {
            Grid = grid;
            Name = grid.DisplayName.ToString();
            Responsibility = BatteryMonitorLogic.ResponsibilityOf(Name);
            AutoRecharge = BatteryMonitorLogic.HasTag(Name, AutoRechargeTag);
            AutoDischarge = BatteryMonitorLogic.HasTag(Name, AutoDischargeTag);
        }

        public CubeGridComponent Grid { get; }
        public string Name { get; }
        public string Responsibility { get; }
        public bool AutoRecharge { get; }
        public bool AutoDischarge { get; }
        public double ChargeDemand { get; set; }
        public List<BatteryDevice> Batteries { get; } = new();
        public List<ConnectorComponent> Connectors { get; } = new();
        public List<GridState> ConnectedGrids { get; } = new();
        public List<PowerableDevice> PowerableBlocks { get; } = new();
        public List<DisplayDevice> Displays { get; } = new();
        private Dictionary<string, BatteryMetrics> MetricsByResponsibility { get; set; } =
            new(StringComparer.OrdinalIgnoreCase);

        public void AggregateBatteries()
        {
            MetricsByResponsibility = Batteries
                .GroupBy(battery => battery.Responsibility, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => BatteryMonitorLogic.Aggregate(group.Select(battery => battery.ToReading())),
                    StringComparer.OrdinalIgnoreCase);
        }

        public BatteryMetrics GetMetrics(string responsibility) =>
            MetricsByResponsibility.TryGetValue(responsibility, out var metrics)
                ? metrics
                : default;
    }

    private sealed class BatteryDevice
    {
        public BatteryDevice(
            ResourceContainerComponent container,
            FunctionalBlockComponent? functional,
            string name,
            string responsibility,
            double stored,
            double capacity,
            double maxInput,
            double maxOutput,
            double flow)
        {
            Container = container;
            Functional = functional;
            Name = name;
            Responsibility = responsibility;
            Stored = stored;
            Capacity = capacity;
            MaxInput = maxInput;
            MaxOutput = maxOutput;
            Flow = flow;
        }

        public ResourceContainerComponent Container { get; }
        public FunctionalBlockComponent? Functional { get; }
        public string Name { get; }
        public string Responsibility { get; }
        public double Stored { get; }
        public double Capacity { get; }
        public double MaxInput { get; }
        public double MaxOutput { get; }
        private double Flow { get; }

        public BatteryReading ToReading() => new(
            Responsibility,
            Stored,
            Capacity,
            Math.Max(Flow, 0),
            MaxInput,
            Math.Max(-Flow, 0),
            MaxOutput,
            Container.Mode switch
            {
                ContainerMode.Charge => BatteryChargeMode.Charge,
                ContainerMode.Discharge => BatteryChargeMode.Discharge,
                _ => BatteryChargeMode.Auto
            });
    }

    private sealed record PowerableDevice(PowerableBlockComponent Block, string Name, string Responsibility);
    private sealed record DisplayDevice(LcdMultiPanelComponent Lcd, FunctionalBlockComponent? Functional, string BlockName)
    {
        public string Responsibility => BatteryMonitorLogic.ResponsibilityOf(BlockName);
    }
}
