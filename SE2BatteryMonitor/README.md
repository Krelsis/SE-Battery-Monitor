# SE2BatteryMonitor

Space Engineers 2 Playtest prototype plugin for monitoring electrical batteries and managing
tagged grids/devices. This is not an SE1 Programmable Block script.

## Run

Unzip the Playtest release package, then double-click `launch.cmd` to find Space Engineers 2
Playtest through Steam and launch it with the plugin. Back up important saves before testing
prototype plugins.

The plugin creates `battery-monitor.json` beside its DLL:

```json
{
  "scanIntervalSeconds": 1
}
```

The interval is hot-reloaded; valid values range from 0.1 to 60 seconds. Battery status is
refreshed each scan.

Power and energy values automatically scale through SI units (for example `W`/`kW`/`MW` and
`Wh`/`kWh`/`MWh`). Prefix and unit capitalization follows SI conventions. Charge and discharge
estimates show at most two whole units, from seconds up through millennia. Month and year
estimates use fixed 30-day months and 365-day years; smaller remainders after the second unit are
omitted.

## Tags

Place tags in grid names, block names, or LCD surface names; SE1 Programmable Block Custom Data
is not available. Tags are detected case-insensitively and recognized tags are corrected to their
documented TitleCase spelling in those names (for example, `[batteryignore]` becomes
`[BatteryIgnore]`).

- Add `[BatteryResponsibility]:[GroupName]` for a group; otherwise the group is `[Default]`.
- Add `[BatteryIgnore]` to exclude a block or LCD surface. Ignored batteries have any existing
  battery status tag removed.
- Add one LCD/cockpit output tag (`[BatterySummary]`, `[BatteryChargeSummary]`, `[BatteryPower]`,
  `[BatteryMaxPower]`, `[BatteryInput]`, `[BatteryMaxInput]`, `[BatteryOutput]`, or
  `[BatteryMaxOutput]`) to the surface's **Display Name**. Every surface is checked independently;
  for cockpit screens, select the surface in its controls and set its Display Name to include the
  tag and its Content Mode to **Text and Image**. Do not append a `:N` surface index.
- For threshold actions, add `[BatteryMonitor]` and one supported `[OnWhen...]` or
  `[OffWhen...]` threshold tag to a functional block. Numeric thresholds use a colon, for
  example `[OffWhenTotalCapacityMoreThanEqualTo]:20`.
- On each connector, enable **Use for parking** on the receiving side (`[AutoRecharge]`) and leave
  it disabled on the supplying side (`[AutoDischarge]`). The plugin adds the role tag if absent,
  updates it in place when the role changes, and removes extra connector role tags. Grid-level
  `[AutoRecharge]` and `[AutoDischarge]` tags remain available
  as overrides for all connectors on that grid; leave them off a grid whose connectors need
  different roles. Connected pairs need one of each role. The healthiest battery stays in Auto,
  the next-healthiest batteries discharge as needed, and remaining batteries charge when an
  upstream source is connected. Roles are recalculated each scan, so batteries can change roles
  as their charge levels change. The plugin reads the game's parking setting without changing it;
  that setting can still affect parking behavior. On disconnect, batteries on grids the plugin
  was managing are immediately returned to Auto, followed by a fresh scan without waiting for the
  normal interval.
- Monitored batteries show their charge as `[Status:NN%]` in their name. Ignoring a battery
  removes this status tag.

## Scope and limits

The plugin is standalone and currently monitors Space Engineers 2 Playtest's built-in electricity
batteries. It does not detect or provide special-case support for other mods or battery types.
It has compile validation only and has not yet been tested in a live game session.

Battery automation requires the plugin to run in the authoritative host or dedicated-server
process. Loading it only on a client joined to someone else's session cannot change server state.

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
