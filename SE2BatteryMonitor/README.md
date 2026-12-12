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

## Scope and limits

The plugin is standalone and currently monitors Space Engineers 2's built-in electricity
batteries. It does not detect or provide special-case support for other mods or battery types.
It has compile validation only and has not yet been tested in a live game session.

Third-party battery support is a future proposal, not an implemented feature. The intended
direction is an opt-in registration API where a battery mod registers its block/component type,
declares which standard battery values and operations it supports, and supplies typed callbacks
for anything the standard SE2 APIs cannot provide. The monitor would consume a shared battery
contract instead of scanning for mods or adding mod-specific code. An optional `[TPBattery]`
marker may identify blocks that require such a provider; a compatible registration would still
be required. The API and marker behavior remain to be designed if a concrete integration is
needed.

Plugin logs are in `%APPDATA%\SpaceEngineers2\BatteryMonitor\`; game logs are in
`%APPDATA%\SpaceEngineers2\Temp\Logs\`.

Uses Harmony (`0Harmony.dll`), MIT licensed. See `0Harmony-LICENSE.txt`.
