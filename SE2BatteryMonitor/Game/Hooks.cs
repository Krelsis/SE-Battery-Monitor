using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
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
    private const double KilojoulesPerKilowattHour = 3600;
    private const string BatteryNameSuffix = " [Status:";
    private static readonly Regex ConnectorRoleSuffixPattern = new(
        @"\s+\[(?:AutoRecharge|AutoDischarge)\]$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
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
    private static readonly ConditionalWeakTable<object, object> ConnectorSignalSubscriptions = new();
    private static readonly object ConnectorSignalSubscriptionMarker = new();
    private static readonly ConditionalWeakTable<object, object> SeenBlocks = new();
    private static readonly object SeenBlockMarker = new();
    private static readonly HashSet<string> InvalidThresholdWarnings = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<ResourceContainerComponent> NewlyDiscoveredBatteries = new();
    private static HashSet<CubeGridComponent> _previouslyAutomatedGrids = new();
    private static bool _slowScanWarning;
    private static bool _loggedAutomationCycleWarning;
    private static bool _loggedFirstScan;
    private static bool _loggedInitialBlockDiagnostics;
    private static bool _loggedLcdDiagnostics;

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

        ManageAutomaticBatteryModes(grids);
        UpdateThresholdDevices(grids);
        UpdateBatteryNames(grids);
        UpdateConnectorNames(grids);
        LogInitialBlockDiagnostics(grids);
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

    private static void LogInitialBlockDiagnostics(IReadOnlyCollection<GridState> grids)
    {
        if (_loggedInitialBlockDiagnostics)
            return;

        _loggedInitialBlockDiagnostics = true;
        var batteries = grids.SelectMany(grid => grid.Batteries.Select(battery => (Grid: grid, Battery: battery)))
            .Take(20)
            .Select(item =>
                $"battery grid='{item.Grid.Name}', name='{item.Battery.Functional?.DisplayName.ToString() ?? "<no functional block>"}', "
                + $"responsibility={item.Battery.Responsibility}, mode={item.Battery.Container.Mode}, "
                + $"linked={item.Grid.UpstreamGrids.Count > 0 || item.Grid.DownstreamGrids.Count > 0}, "
                + $"roleOverride={item.Grid.DefaultAutomationRole}");
        var connectors = grids.SelectMany(grid => grid.Connectors.Select(connector => (Grid: grid, Connector: connector)))
            .Take(20)
            .Select(item =>
                $"connector grid='{item.Grid.Name}', name='{item.Connector.Functional?.DisplayName.ToString() ?? "<no functional block>"}', "
                + $"role={item.Connector.Role}, linked={item.Grid.UpstreamGrids.Count > 0 || item.Grid.DownstreamGrids.Count > 0}");

        Log.Write(
            $"Initial block diagnostics: grids={grids.Count}, batteries={grids.Sum(grid => grid.Batteries.Count)}, "
            + $"connectors={grids.Sum(grid => grid.Connectors.Count)}. "
            + string.Join(" | ", batteries.Concat(connectors)));
    }

    private static void CollectBlock(GridState state, CubeBlockComponent block)
    {
        var entity = block.Entity;
        var newlyDiscovered = _loggedFirstScan && !SeenBlocks.TryGetValue(entity, out _);
        SeenBlocks.GetValue(entity, _ => SeenBlockMarker);
        var functional = entity.TryGet<FunctionalBlockComponent>();
        var name = functional?.DisplayName.ToString() ?? string.Empty;
        var container = entity.TryGet<ResourceContainerComponent>();
        if (BatteryMonitorLogic.HasTag(name, BatteryIgnoreTag))
        {
            if (newlyDiscovered)
                Log.Write($"New block discovered on grid '{state.Name}': '{name}' is ignored by [BatteryIgnore].");
            if (container is not null && IsElectricity(container))
                RemoveBatteryStatus(functional);
            return;
        }

        var isElectricityContainer = container is not null && IsElectricity(container);
        if (container is not null && isElectricityContainer)
        {
            var data = container.ResourceEntity.GetReadPtr<ResourceContainerComponent.ResourceContainerData>();
            var definition = data.Definition;
            var flow = (double)container.CurrentChargeFlowRate;
            state.Batteries.Add(new BatteryDevice(
                container,
                functional,
                name,
                BatteryMonitorLogic.ResponsibilityOf(name),
                (double)container.CurrentChargeValue / KilojoulesPerKilowattHour,
                (double)container.MaxChargeValue / KilojoulesPerKilowattHour,
                (double)definition.MaxChargingRate,
                (double)definition.MaxDischargeRate,
                flow));
            if (newlyDiscovered)
                NewlyDiscoveredBatteries.Add(container);
        }

        var connector = entity.TryGet<ConnectorComponent>();
        var alignment = entity.TryGet<MechanicalBlockCounterpartAlignmentComponent>();
        var useForParking = alignment?.UseForParking ?? false;
        var connectorRole = state.DefaultAutomationRole != ConnectorAutomationRole.None
            ? state.DefaultAutomationRole
            : useForParking
                ? ConnectorAutomationRole.AutoRecharge
                : ConnectorAutomationRole.AutoDischarge;
        if (connector is not null)
        {
            if (!ConnectorSignalSubscriptions.TryGetValue(entity, out _))
            {
                MechanicalBlockComponent.IsConnectedChangedSignal.Subscribe(
                    entity,
                    (changedEntity, isConnected) => Main.Run(() =>
                    {
                        try
                        {
                            if (!isConnected)
                            {
                                var block = changedEntity.TryGet<CubeBlockComponent>();
                                if (block is not null)
                                    RestoreManagedGridToAuto(block.Grid);
                            }
                        }
                        finally
                        {
                            BatteryMonitorPlugin.RequestImmediateScan();
                        }
                    }));
                ConnectorSignalSubscriptions.Add(entity, ConnectorSignalSubscriptionMarker);
            }

            state.AddConnector(connector, functional, alignment?.UseForParking ?? false);
        }

        var lcd = entity.TryGet<LcdMultiPanelComponent>();
        if (lcd is not null)
            state.Displays.Add(new DisplayDevice(lcd, functional, name));

        if (newlyDiscovered)
        {
            Log.Write(
                $"New block discovered on grid '{state.Name}': '{name}', functional={functional is not null}, "
                + $"electricityContainer={isElectricityContainer}, resourceType={container?.ResourceType.Name.ToString() ?? "<none>"}, "
                + $"connector={connector is not null}, useForParking={(alignment is null ? "<missing>" : useForParking.ToString())}, role={connectorRole}, "
                + $"lcd={lcd is not null}, ignored={BatteryMonitorLogic.HasTag(name, BatteryIgnoreTag)}.");
        }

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

    private static void RestoreManagedGridToAuto(CubeGridComponent grid)
    {
        if (!_previouslyAutomatedGrids.Contains(grid))
            return;

        var responsibility = BatteryMonitorLogic.ResponsibilityOf(grid.DisplayName.ToString());
        grid.VisitAllBlocksWithComponent<CubeBlockComponent>(
            block =>
            {
                var entity = block.Entity;
                var functional = entity.TryGet<FunctionalBlockComponent>();
                var name = functional?.DisplayName.ToString() ?? string.Empty;
                if (BatteryMonitorLogic.HasTag(name, BatteryIgnoreTag)
                    || !SameResponsibility(BatteryMonitorLogic.ResponsibilityOf(name), responsibility))
                {
                    return;
                }

                var container = entity.TryGet<ResourceContainerComponent>();
                if (container is not null
                    && IsElectricity(container)
                    && container.Mode != ContainerMode.Auto)
                {
                    container.Mode = ContainerMode.Auto;
                }
            },
            includeSubgrids: false);
    }

    private static void ResolveConnections(List<GridState> grids)
    {
        foreach (var state in grids)
        {
            foreach (var connector in state.Connectors)
            {
                if (!connector.Block.IsConnected || connector.Block.ConnectedEntity is null)
                    continue;

                var connectedConnector = connector.Block.GetConnectedComponent() as ConnectorComponent;
                if (connectedConnector is null)
                    continue;

                var connectedGrid = connector.Block.GetConnectedRoot().TryGet<CubeGridComponent>();
                if (connectedGrid is null || ReferenceEquals(connectedGrid, state.Grid))
                    continue;

                var connectedState = grids.FirstOrDefault(candidate => ReferenceEquals(candidate.Grid, connectedGrid));
                var connectedPort = connectedState?.Connectors.FirstOrDefault(
                    candidate => ReferenceEquals(candidate.Block, connectedConnector));
                if (connectedState is null || connectedPort is null)
                    continue;

                if (connector.Role == ConnectorAutomationRole.AutoDischarge
                    && connectedPort.Role == ConnectorAutomationRole.AutoRecharge)
                {
                    AddGridLink(state.DownstreamGrids, connectedState);
                }
                else if (connector.Role == ConnectorAutomationRole.AutoRecharge
                    && connectedPort.Role == ConnectorAutomationRole.AutoDischarge)
                {
                    AddGridLink(state.UpstreamGrids, connectedState);
                }
            }
        }
    }

    private static void AddGridLink(List<GridState> links, GridState grid)
    {
        if (!links.Contains(grid))
            links.Add(grid);
    }

    private static void ManageAutomaticBatteryModes(List<GridState> grids)
    {
        var currentlyAutomatedGrids = new HashSet<CubeGridComponent>();
        foreach (var grid in GetBatteryModeUpdateOrder(grids))
        {
            grid.ChargeDemand = 0;
            var hasActiveConnection = grid.UpstreamGrids.Count > 0 || grid.DownstreamGrids.Count > 0;
            var wasPreviouslyAutomated = _previouslyAutomatedGrids.Contains(grid.Grid);
            var shouldManage = grid.DefaultAutomationRole != ConnectorAutomationRole.None
                || hasActiveConnection
                || wasPreviouslyAutomated;
            if (!shouldManage)
            {
                foreach (var battery in grid.Batteries.Where(battery => NewlyDiscoveredBatteries.Contains(battery.Container)))
                {
                    Log.Write(
                        $"New battery '{battery.Name}' on grid '{grid.Name}' was detected but not mode-managed: "
                        + "no recognized connector link, grid role override, or previous automation.");
                }
                continue;
            }

            if (hasActiveConnection)
                currentlyAutomatedGrids.Add(grid.Grid);

            var batteries = grid.Batteries
                .Where(battery => SameResponsibility(battery.Responsibility, grid.Responsibility))
                .ToList();
            foreach (var battery in grid.Batteries.Where(
                battery => NewlyDiscoveredBatteries.Contains(battery.Container)
                    && !SameResponsibility(battery.Responsibility, grid.Responsibility)))
            {
                Log.Write(
                    $"New battery '{battery.Name}' on grid '{grid.Name}' was excluded from mode management: "
                    + $"responsibility '{battery.Responsibility}' does not match grid responsibility '{grid.Responsibility}'.");
            }
            var metrics = grid.GetMetrics(grid.Responsibility);
            var canRecharge = grid.UpstreamGrids.Count > 0 && metrics.Stored < metrics.Capacity;
            var requiredPower = grid.DownstreamGrids.Sum(downstream => downstream.ChargeDemand);
            var plan = BatteryMonitorLogic.PlanBatteryModes(
                batteries.Select(battery => battery.ToReading()).ToArray(),
                requiredPower,
                canRecharge);
            var chargeDemand = 0d;

            for (var index = 0; index < batteries.Count; index++)
            {
                var battery = batteries[index];
                var mode = plan.Modes[index] switch
                {
                    BatteryChargeMode.Charge => ContainerMode.Charge,
                    BatteryChargeMode.Discharge => ContainerMode.Discharge,
                    _ => ContainerMode.Auto
                };
                if (mode == ContainerMode.Charge
                    && battery.Container.Mode != ContainerMode.Charge
                    && battery.Flow < 0)
                {
                    // Playtest can zero stored charge if Charge is enabled while the previous flow is discharging.
                    mode = ContainerMode.Auto;
                }

                if (NewlyDiscoveredBatteries.Contains(battery.Container))
                {
                    Log.Write(
                        $"New battery '{battery.Name}' on grid '{grid.Name}' was mode-managed: "
                        + $"{battery.Container.Mode} -> {mode}, connected={hasActiveConnection}, "
                        + $"role={grid.DefaultAutomationRole}, responsibility={battery.Responsibility}.");
                }
                SetBatteryMode(battery, mode);
                if (mode == ContainerMode.Charge)
                    chargeDemand += Math.Max(battery.MaxInput, 0);
            }

            grid.ChargeDemand = chargeDemand;
        }

        NewlyDiscoveredBatteries.Clear();
        _previouslyAutomatedGrids = currentlyAutomatedGrids;
    }

    private static List<GridState> GetBatteryModeUpdateOrder(List<GridState> grids)
    {
        var visited = new HashSet<GridState>();
        var visiting = new HashSet<GridState>();
        var path = new List<GridState>();
        var cyclicLinks = new HashSet<(GridState Source, GridState Target)>();

        void FindCyclicLinks(GridState grid)
        {
            visited.Add(grid);
            visiting.Add(grid);
            path.Add(grid);

            foreach (var downstream in grid.DownstreamGrids)
            {
                if (visiting.Contains(downstream))
                {
                    var cycleStart = path.IndexOf(downstream);
                    for (var index = cycleStart; index < path.Count - 1; index++)
                        cyclicLinks.Add((path[index], path[index + 1]));
                    cyclicLinks.Add((grid, downstream));
                }
                else if (!visited.Contains(downstream))
                {
                    FindCyclicLinks(downstream);
                }
            }

            path.RemoveAt(path.Count - 1);
            visiting.Remove(grid);
        }

        foreach (var grid in grids)
        {
            if (!visited.Contains(grid))
                FindCyclicLinks(grid);
        }

        foreach (var (source, target) in cyclicLinks)
        {
            source.DownstreamGrids.Remove(target);
            target.UpstreamGrids.Remove(source);
        }

        if (cyclicLinks.Count > 0 && !_loggedAutomationCycleWarning)
        {
            _loggedAutomationCycleWarning = true;
            Log.Write("Battery automation connector roles form a cycle; cyclic links are ignored.");
        }

        var result = new List<GridState>(grids.Count);
        visited.Clear();

        void AddAfterDownstream(GridState grid)
        {
            if (!visited.Add(grid))
                return;

            foreach (var downstream in grid.DownstreamGrids)
                AddAfterDownstream(downstream);

            result.Add(grid);
        }

        foreach (var grid in grids)
            AddAfterDownstream(grid);

        return result;
    }

    private static ConnectorAutomationRole AutomationRoleOf(string name)
    {
        if (BatteryMonitorLogic.HasTag(name, AutoRechargeTag))
            return ConnectorAutomationRole.AutoRecharge;
        if (BatteryMonitorLogic.HasTag(name, AutoDischargeTag))
            return ConnectorAutomationRole.AutoDischarge;
        return ConnectorAutomationRole.None;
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

    private static void UpdateConnectorNames(IEnumerable<GridState> grids)
    {
        foreach (var connector in grids.SelectMany(grid => grid.Connectors))
        {
            if (connector.Functional is null)
                continue;

            var rawName = connector.Functional.DisplayName.RawText ?? string.Empty;
            var baseName = ConnectorRoleSuffixPattern.Replace(rawName, string.Empty).TrimEnd();
            var roleTag = connector.Role switch
            {
                ConnectorAutomationRole.AutoRecharge => AutoRechargeTag,
                ConnectorAutomationRole.AutoDischarge => AutoDischargeTag,
                _ => string.Empty
            };
            if (roleTag.Length == 0)
                continue;

            var updatedName = $"{baseName} {roleTag}";
            if (!string.Equals(rawName, updatedName, StringComparison.Ordinal))
                connector.Functional.DisplayName = new LocalizableText(updatedName);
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
        var displayCount = 0;
        var surfaceCount = 0;
        var taggedSurfaceCount = 0;
        var textUpdateCount = 0;
        var samples = new List<string>();

        foreach (var grid in grids)
        {
            foreach (var display in grid.Displays)
            {
                displayCount++;
                if (BatteryMonitorLogic.HasTag(display.BlockName, BatteryIgnoreTag))
                    continue;

                var displaySurfaceCount = display.Lcd.SurfaceCount;
                for (var surfaceIndex = 0; surfaceIndex < displaySurfaceCount; surfaceIndex++)
                {
                    surfaceCount++;
                    var surfaceName = display.Lcd.GetSurfaceEffectiveDisplayName(surfaceIndex);
                    if (BatteryMonitorLogic.HasTag(surfaceName, BatteryIgnoreTag))
                        continue;

                    var displayTag = FindDisplayTag(surfaceName);
                    var updated = false;
                    var currentTextLength = 0;
                    var newTextLength = 0;
                    if (displayTag is not null)
                    {
                        taggedSurfaceCount++;
                        var currentText = display.Lcd.GetSurfaceState(surfaceIndex).Text;
                        currentTextLength = currentText?.Length ?? 0;
                        var responsibility = BatteryMonitorLogic.HasTag(surfaceName, "[BatteryResponsibility]")
                            ? BatteryMonitorLogic.ResponsibilityOf(surfaceName)
                            : display.Responsibility;
                        var metrics = grid.GetMetrics(responsibility);
                        var text = BatteryMonitorLogic.DisplayValue(displayTag, metrics, responsibility);
                        newTextLength = text.Length;
                        if (!string.Equals(currentText, text, StringComparison.Ordinal))
                        {
                            display.Lcd.SetSurfaceText(surfaceIndex, text);
                            textUpdateCount++;
                            updated = true;
                        }
                    }

                    if (!_loggedLcdDiagnostics
                        && samples.Count < 20
                        && (displayTag is not null || samples.Count < 8))
                    {
                        samples.Add(
                            $"{display.BlockName} surface {surfaceIndex}: '{surfaceName}', tag={displayTag ?? "<none>"}, textLength={currentTextLength}->{newTextLength}, wrote={updated}");
                    }
                }
            }
        }

        if (!_loggedLcdDiagnostics)
        {
            _loggedLcdDiagnostics = true;
            Log.Write(
                $"LCD diagnostics: displays={displayCount}, surfaces={surfaceCount}, tagged={taggedSurfaceCount}, textUpdates={textUpdateCount}. "
                + string.Join(" | ", samples));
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

    private enum ConnectorAutomationRole
    {
        None,
        AutoRecharge,
        AutoDischarge
    }

    private sealed class GridState
    {
        public GridState(CubeGridComponent grid)
        {
            Grid = grid;
            Name = grid.DisplayName.ToString();
            Responsibility = BatteryMonitorLogic.ResponsibilityOf(Name);
            DefaultAutomationRole = AutomationRoleOf(Name);
        }

        public void AddConnector(
            ConnectorComponent connector,
            FunctionalBlockComponent? functional,
            bool useForParking)
        {
            var role = DefaultAutomationRole != ConnectorAutomationRole.None
                ? DefaultAutomationRole
                : useForParking
                    ? ConnectorAutomationRole.AutoRecharge
                    : ConnectorAutomationRole.AutoDischarge;
            Connectors.Add(new ConnectorDevice(connector, functional, role));
        }

        public CubeGridComponent Grid { get; }
        public string Name { get; }
        public string Responsibility { get; }
        public ConnectorAutomationRole DefaultAutomationRole { get; }
        public double ChargeDemand { get; set; }
        public List<BatteryDevice> Batteries { get; } = new();
        public List<ConnectorDevice> Connectors { get; } = new();
        public List<GridState> UpstreamGrids { get; } = new();
        public List<GridState> DownstreamGrids { get; } = new();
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

    private sealed record ConnectorDevice(
        ConnectorComponent Block,
        FunctionalBlockComponent? Functional,
        ConnectorAutomationRole Role);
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
        public double Flow { get; }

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
