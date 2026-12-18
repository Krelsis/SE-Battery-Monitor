# SE-Battery-Monitor

A Space Engineers 2 prototype plugin that scans active grids for electrical battery resource
containers, reports charge and flow, manages batteries when grids dock, controls tagged blocks,
and writes summaries to tagged LCD surfaces.

## Requirements

- Space Engineers 2 Playtest (Steam, app ID `5568860`). This branch targets Playtest `4.2.0.1559`.
- .NET 9 SDK to build from source.

## Build and run

From the repository root:

```powershell
dotnet build .\SE2BatteryMonitor.sln -c Release
.\SE2BatteryMonitor\run-game.ps1
```

On this branch, `run-game.ps1` builds against the Playtest assemblies, deploys a copy of the
plugin, then launches **Space Engineers 2 Playtest**. It stops if the game is already running
because the game locks the deployed plugin DLL. To build and deploy without launching, use
`.\SE2BatteryMonitor\run-game.ps1 -NoLaunch`. Retail remains on the `SE2` branch.

The script locates the Playtest Steam installation automatically and remembers its path separately
from the retail install. A shareable Playtest release package can be created with
`.\SE2BatteryMonitor\package.ps1`.

## Configuration and polling

The plugin creates `battery-monitor.json` beside its DLL. The default scans once per second:

```json
{
  "scanIntervalSeconds": 1
}
```

The value is hot-reloaded and must be between `0.1` and `60` seconds. Invalid values are logged;
the last valid interval remains active.

## Units

Power and stored energy use SI prefixes selected for readability: `W`, `kW`, `MW`, `GW`, and
higher for power; `Wh`, `kWh`, `MWh`, `GWh`, and higher for energy. Unit capitalization follows
SI conventions (`k` lowercase, `W` uppercase, `h` lowercase). Charge and discharge estimates use
seconds, minutes, hours, days, weeks, 30-day months, 365-day years, decades, centuries, and
millennia. They show at most two whole units: the largest unit and the next smaller nonzero unit.
Smaller remainders after the second unit are omitted.

## Tags

SE2 plugins do not use the SE1 Programmable Block or its Custom Data. Put tags in block names,
grid names, or LCD surface names as noted below. Tags are detected case-insensitively and
recognized tags are corrected to their documented TitleCase spelling in those names (for example,
`[batteryignore]` becomes `[BatteryIgnore]`). Responsibility groups use
`[BatteryResponsibility]:[GroupName]`; ungrouped batteries and devices use `[Default]`.

- **Ignore:** Add `[BatteryIgnore]` to a battery, device, LCD, or LCD surface name. Ignored
  batteries are excluded from monitoring and have any existing battery status tag removed.
- **LCD and cockpit output:** Add one of `[BatteryPower]`, `[BatteryMaxPower]`, `[BatteryInput]`,
  `[BatteryMaxInput]`, `[BatteryOutput]`, `[BatteryMaxOutput]`, `[BatterySummary]`,
  `[BatteryStatus]`, `[BatteryChargeSummary]`, or `[BatteryChargeStatus]` to the surface's
  **Display Name**. Each surface is checked independently; only surfaces whose Display Name
  contains a tag are updated. On cockpits, select the screen surface in its controls and put the
  tag in that surface's Display Name; set its Content Mode to **Text and Image**. Do not append
  a `:N` surface index.
- **Threshold-controlled blocks:** Add `[BatteryMonitor]` and one threshold tag to a functional
  block's name. Optional responsibility tags select which battery group drives the threshold.
  Supported metrics are Capacity, Input, and Output. The `Full` forms switch at 98%; numeric
  forms accept a percentage after a colon, for example
  `[OffWhenTotalCapacityMoreThanEqualTo]:20`. `MoreThan` is strict; `MoreThanEqualTo` includes
  the boundary. The corresponding `OnWhen...` tags invert the action.
- **Docking management:** On each connector, enable **Use for parking** on the receiving side
  (`[AutoRecharge]`) and leave it disabled on the supplying side (`[AutoDischarge]`). The plugin
  adds the resulting role tag to the connector name if absent, updates it in place when the role
  changes, and removes extra connector role tags. Grid-level `[AutoRecharge]` or
  `[AutoDischarge]` tags remain available as overrides for all connectors on that grid; leave
  them off a grid when its connectors need different roles. A connected pair must have one of
  each role. The healthiest battery stays in Auto; the next-healthiest batteries discharge as
  needed for connected receivers, and the remaining batteries charge when an upstream supply is
  connected. Battery roles are recalculated each scan as charge levels change. The plugin reads
  the game's parking setting without changing it; that setting can still affect parking behavior.
  On disconnect, batteries on grids the plugin was managing are immediately returned to Auto,
  followed by a fresh scan without waiting for the normal interval.
- **Battery status names:** Monitored batteries receive a `[Status:NN%]` suffix that is
  refreshed during each scan. Add `[BatteryIgnore]` to stop monitoring and remove this suffix.

## Scope and limitations

- This is a plugin, not an SE1 Programmable Block script. There is no PB screen; use LCD
  surfaces for reports. SE1 Custom Data tags are not read.
- Battery monitoring currently targets Space Engineers 2's built-in electricity batteries.
  The plugin is standalone: it does not detect, depend on, or contain special-case support for
  other mods or battery types.
- Grid scans and updates run on the game thread. The plugin logs scans that exceed its
  approximately 8 ms work budget. Test in a backed-up world before relying on automatic controls.
- Battery automation requires the plugin to run in the authoritative host or dedicated-server
  process. Loading it only on a client joined to someone else's session cannot change server state.
- The plugin has been compile-validated against the Playtest build, but not yet tested in a live
  Playtest session.

## Future third-party battery integration (proposal only)

The current plugin will remain standalone and support the game's built-in batteries. If other
battery types appear in the future, compatibility should be opt-in and provided by their authors,
not added through mod discovery or plugin-specific knowledge of each mod.

The proposed approach is to expose a documented registration API that lets a third-party mod
register a provider for its battery block/component type. A registration would describe which
standard battery values and operations the block supports (such as stored energy, capacity,
input/output rates, and charge mode), and provide typed callbacks for values or operations that
cannot be obtained through the normal SE2 battery APIs. Where standard APIs already provide all
required data, the provider could declare that mapping without custom callbacks. The monitor
would consume the common battery contract, without knowing which mod supplied it.

An optional `[TPBattery]` marker could identify blocks that expect a registered third-party
provider. It would be only a marker, not a way to discover or interrogate mods. A block should be
included only when a compatible provider is registered; if its values are already available
through standard APIs, the provider can normalize the marker away while preserving unrelated
display and behavior tags. The exact API, registration lifecycle, and marker behavior remain to
be designed if a real integration need arises. No third-party registration or `[TPBattery]`
handling is implemented today.

## Logs and dependencies

- Plugin logs: `%APPDATA%\SpaceEngineers2\BatteryMonitor\`
- Game logs: `%APPDATA%\SpaceEngineers2\Temp\Logs\`
- Uses Harmony (`0Harmony.dll`), MIT licensed; see
  [the bundled licence](./SE2BatteryMonitor/tools/0Harmony-LICENSE.txt).

The repository retains its MIT license in [LICENSE](./LICENSE).
