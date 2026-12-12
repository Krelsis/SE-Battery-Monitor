# SE-Battery-Monitor

A Space Engineers 2 prototype plugin that scans active grids for electrical battery resource
containers, reports charge and flow, manages batteries when grids dock, controls tagged blocks,
and writes summaries to tagged LCD surfaces.

## Requirements

- Space Engineers 2 (Steam). The plugin was built against game version `4.1.1.97`.
- .NET 9 SDK to build from source.

## Build and run

From the repository root:

```powershell
dotnet build .\SE2BatteryMonitor.sln -c Debug
.\SE2BatteryMonitor\run-game.ps1
```

`run-game.ps1` builds, deploys a copy of the plugin, then launches the game. It stops if Space
Engineers 2 is already running because the game locks the loaded plugin DLL. To build and deploy
without launching, use `.\SE2BatteryMonitor\run-game.ps1 -NoLaunch`.

The script locates the Steam installation automatically. A shareable release package can be
created with `.\SE2BatteryMonitor\package.ps1`.

## Configuration and polling

The plugin creates `battery-monitor.json` beside its DLL. The default scans once per second:

```json
{
  "scanIntervalSeconds": 1
}
```

The value is hot-reloaded and must be between `0.1` and `60` seconds. Invalid values are logged;
the last valid interval remains active.

## Tags

SE2 plugins do not use the SE1 Programmable Block or its Custom Data. Put tags in block names,
grid names, or LCD surface names as noted below. Responsibility groups use
`[BatteryResponsibility]:[GroupName]`; ungrouped batteries and devices use `[Default]`.

- **Ignore:** Add `[BatteryIgnore]` to a battery, device, LCD, or LCD surface name.
- **LCD output:** Add one of `[BatteryPower]`, `[BatteryMaxPower]`, `[BatteryInput]`,
  `[BatteryMaxInput]`, `[BatteryOutput]`, `[BatteryMaxOutput]`, `[BatterySummary]`,
  `[BatteryStatus]`, `[BatteryChargeSummary]`, or `[BatteryChargeStatus]` to the LCD block or
  surface name. A tag on the surface name takes precedence. For a specific surface, append
  `:N`, where `N` is zero-based (for example, `[BatterySummary]:0`). Without an index, output
  goes to the first surface.
- **Threshold-controlled blocks:** Add `[BatteryMonitor]` and one threshold tag to a functional
  block's name. Optional responsibility tags select which battery group drives the threshold.
  Supported metrics are Capacity, Input, and Output. The `Full` forms switch at 98%; numeric
  forms accept a percentage after a colon, for example
  `[OffWhenTotalCapacityMoreThanEqualTo]:20`. `MoreThan` is strict; `MoreThanEqualTo` includes
  the boundary. The corresponding `OnWhen...` tags invert the action.
- **Docking management:** Add `[AutoRecharge]` to a ship grid name and `[AutoDischarge]` to a
  base grid name. The docked ship keeps its healthiest battery in Auto mode and charges the
  others. The base discharges enough batteries to support the ship's charging rate while
  reserving at least half of its batteries (rounded up) in Auto mode.
- **Battery status names:** Battery names receive a `[BatteryMonitorStatus:NN%]` suffix that is
  refreshed during each scan.

## Scope and limitations

- This is a plugin, not an SE1 Programmable Block script. There is no PB screen; use LCD
  surfaces for reports. SE1 Custom Data tags are not read.
- Battery monitoring currently targets Space Engineers 2's built-in electricity batteries.
  The plugin is standalone: it does not detect, depend on, or contain special-case support for
  other mods or battery types.
- Grid scans and updates run on the game thread. The plugin logs scans that exceed its
  approximately 8 ms work budget. Test in a backed-up world before relying on automatic controls.
- The plugin has been compile-validated, but not yet tested in a live game session.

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
