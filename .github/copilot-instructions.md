# Copilot instructions

## Project

- For Space Engineers 2 plugin development, debugging, builds, and packaging, use Keen's
  `prototype-engineers` skill. If it is not registered, read and follow
  `%USERPROFILE%\prototype-engineers-skill\prototype-engineers\SKILL.md` as ordinary files,
  using the Copilot guidance in `%USERPROFILE%\prototype-engineers-skill\setup\other-assistants.md`.
  If the installed files are unavailable, tell the user and follow repository guidance instead.
  The skill targets retail, so use this repository's branch-specific Playtest setup and
  game APIs for Playtest work; do not assume the skill's retail instructions apply there.
- This is a standalone Space Engineers 2 plugin, not an SE1 programmable-block script.
  It monitors the game's electricity batteries, manages docked-grid battery modes, and
  updates tagged blocks and LCD surfaces. Third-party battery integration is only a
  proposal; do not assume other battery mods exist.
- `SE2` targets retail; `SE2-multiplayer-playtest` targets Playtest. Check the current
  branch, game API, and local changes before building, switching branches, or porting a fix.
  Keep features and behavior in sync: apply new features, fixes, and tweaks to both branches,
  adapting each to its game API unless the user specifies otherwise. The branches differ;
  do not blindly copy Playtest-specific game logic into retail.
- When switching branches during this workflow, commit the relevant changes locally rather than
  stashing them. Ask for approval before committing if the user has not already authorized it;
  preserve unrelated changes and do not switch until it is safe.
- `SE2BatteryMonitor\BatteryMonitorLogic.cs` contains game-independent logic;
  `Game\Hooks.cs` interacts with the game. `BatteryMonitorPlugin.cs` schedules scans on
  the engine thread. `SE2Core` is shared vendored code with branch-specific adaptations.
- Follow `README.md` and `SE2BatteryMonitor\README.md` for tags, behavior, and configuration.
  Tags are case-insensitive. Preserve unrelated name text and tags from other plugins;
  connector role tags must be updated in place rather than repeatedly appended.
- Playtest battery changes must preserve the protection against switching directly to
  Charge while the previous flow is negative. Test game-dependent behavior in a backed-up
  world and distinguish build validation from actual in-game validation.

## Build and release

- Build on the appropriate branch with `dotnet build .\SE2BatteryMonitor.sln -c Release`.
  Retail uses `Game2Dir.local.props`; Playtest uses `PlaytestGame2Dir.local.props`.
  These files are machine-specific; do not commit them.
- For a requested release, select a new SemVer version by checking existing tags and
  `SE2BatteryMonitor\dist`. Playtest versions use a prerelease identifier such as
  `0.1.4-multiplayer-playtest`. Never overwrite an existing version or package.
- Run `.\SE2BatteryMonitor\package.ps1 -Version '<version>'` on each requested branch.
  The script deletes its existing `dist\stage` and target ZIP, so check both paths first
  and preserve any existing files. Verify the archive contents, DLL, and `built-for.txt`
  against the correct game build.
- For the normal two-branch feature workflow, package both variants for testing, then prepare
  the Playtest launcher as described below. Verify the builds and deployed DLL hashes, and
  wait for the user to test and confirm the changes work as intended in game.
- After user confirmation, deploy the matching packages to the normal retail and multiplayer
  launcher plugin folders, unless the user specifies otherwise. Reuse the verified packages;
  never overwrite an existing version or package.
- Push both branches only after user confirmation and if the user has asked or approved the push.
  Provide separate release notes for retail and Playtest in copyable GitHub Markdown code blocks,
  summarizing user-visible changes and testing limitations.
- Do not commit, push, publish, or create GitHub releases unless the user asks or approves.
  Report branch and release status accurately.

## Local launcher deployment

- On the owner's PC, the shared launcher root is
  `E:\Tools\Coding\SourceTree Clones\C#\Space Engineers\launch folders`. Retail and Playtest use
  `retail\plugins\BatteryMonitor` and `multiplayer\plugins\BatteryMonitor` respectively.
- Before updating the normal multiplayer launcher plugin, ask whether the user wants a separate
  temporary test launcher first. If yes, create one with the existing multiplayer launcher and
  plugins, replacing only Battery Monitor with the matching test package; preserve settings.
  If no, deploy to the normal multiplayer plugin folder for user testing.
- Keep plugin folder names plain and unversioned (for example `plugins\BatteryMonitor`) so
  launcher and configuration paths need not change for each release.
- After the user confirms the test works, finish the normal deployment and remove the temporary
  test launcher if one was created. Only remove the specific test folder created for this task
  after confirming it is no longer in use and contains no user data that needs preservation.
- When updating a launcher installation, update only the Battery Monitor files
  in the appropriate plugin folder from its matching package, including `built-for.txt`
  and dependencies if changed. Preserve `battery-monitor.json`, `config.ini`, other
  plugins, and the launcher scripts; do not return to the old root-level launchers.
- The game can lock loaded DLLs. Do not stop a running game or overwrite its loaded plugin;
  wait for the user to close it. Verify deployed DLL hashes match the package and report
  any pending deployment.
