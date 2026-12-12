# SE2BatteryMonitor

Space Engineers 2 prototype plugin for monitoring electrical batteries and managing tagged
grids/devices. This is not an SE1 Programmable Block script.

## Run

Unzip the release package, then double-click `launch.cmd` to find Space Engineers 2 through Steam
and launch it with the plugin. Back up important saves before testing prototype plugins.

The plugin creates `battery-monitor.json` beside its DLL:

```json
{
  "scanIntervalSeconds": 1
}
```

The interval is hot-reloaded; valid values range from 0.1 to 60 seconds. Battery status is
refreshed each scan.

## Tags

Place tags in grid names, block names, or LCD surface names; SE1 Programmable Block Custom Data
is not available.

- Add `[BatteryResponsibility]:[GroupName]` for a group; otherwise the group is `[Default]`.
- Add `[BatteryIgnore]` to exclude a block or LCD surface.
- Add one LCD tag (`[BatterySummary]`, `[BatteryChargeSummary]`, `[BatteryPower]`,
  `[BatteryMaxPower]`, `[BatteryInput]`, `[BatteryMaxInput]`, `[BatteryOutput]`, or
  `[BatteryMaxOutput]`) to an LCD or surface name. Append `:N` to target the zero-based surface
  index.
- For threshold actions, add `[BatteryMonitor]` and one supported `[OnWhen...]` or
  `[OffWhen...]` threshold tag to a functional block. Numeric thresholds use a colon, for
  example `[OffWhenTotalCapacityMoreThanEqualTo]:20`.
- Add `[AutoRecharge]` to the ship grid name and `[AutoDischarge]` to the base grid name for
  docking automation.

## Limits

Only SE2 electricity resource containers are currently scanned. The SE1 FluidBattery integration
used custom reactor properties from an SE1 mod and has no verified SE2 API equivalent. The plugin
has compile validation only and has not yet been tested in a live game session.

Plugin logs are in `%APPDATA%\SpaceEngineers2\BatteryMonitor\`; game logs are in
`%APPDATA%\SpaceEngineers2\Temp\Logs\`.

Uses Harmony (`0Harmony.dll`), MIT licensed. See `0Harmony-LICENSE.txt`.
