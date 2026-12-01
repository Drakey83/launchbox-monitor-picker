# Contributing

Thanks for helping. Bug reports with a log file attached are the most useful contribution of all.

## Reporting a bug

1. In Settings → General, turn on **Detailed (debug) logging**.
2. Reproduce the problem.
3. Open a [bug report](https://github.com/Drakey83/launchbox-monitor-picker/issues/new?template=bug_report.yml).
   Attach the newest file from `%APPDATA%\LaunchBoxMonitorPicker\logs` (tray → **Open Log Folder**).
   Say which game, collection and emulator it was, and describe your monitors.
4. For stutter or slowdown in a DOSBox game, also turn on **Measure DOSBox games while they run**,
   play for a minute, and attach `game-timing.log` from the same folder.

## Development

- Windows 10 or 11 and the .NET 10 SDK (`global.json`), with an editor that supports .NET 10
  (current Visual Studio, Rider or VS Code).
- The LaunchBox plugin projects target .NET Core 3.1 on purpose (they run inside every LaunchBox from
  11.x on). Only use APIs that exist there; `LaunchBoxRuntimeCompatibilityTests` checks this against
  every LaunchBox installed on your machine.
- The native window-creation hook (`native/hook`, C) needs the Visual Studio C++ build tools. Build it
  with `./build/native.ps1` (x86 and x64, warnings as errors); the app build copies it into `hook\`.
- `dotnet build -c Release` builds everything with warnings treated as errors, as CI does.
- `dotnet test -c Release` runs all tests.
- Test emulator changes on real hardware with the game routed by the app, in a scene with mouse
  movement, and check `game-timing.log` with measuring turned on.

### Ground rules

- **Core stays pure.** All logic goes in `LaunchBoxMonitorPicker.Core`, with no UI and no P/Invoke.
  Anything the OS does goes behind an interface in `Core/Platform`, implemented in
  `LaunchBoxMonitorPicker.Win32`.
- **Every Core change has tests.** Tests use the fakes in `tests/.../Fakes` and must never call the
  real display, window or process APIs.
- **The plugin stays thin.** It references only the BCL and the LaunchBox API stub. It must never
  throw into LaunchBox, and it waits only within a bounded time.
- **Never hardcode a setup.** No monitor index, count, resolution, refresh rate, path or game.
  Everything is discovered at runtime and identified by stable IDs.
- **Only touch what we must.** Only the launched game's window is moved. A display change we make
  is always journaled and restored.
- **Small commits.** One feature per commit, with a clear message. `main` must always build and
  pass its tests.

### Pull requests

1. Branch from `main`.
2. Add or update tests.
3. Update `CHANGELOG.md` under **Unreleased**.
4. Make sure CI is green.
5. Fill in the pull request template, including how you tested on real hardware if the change
   affects window or display behaviour.

### Releasing (maintainers)

1. Move the **Unreleased** notes in `CHANGELOG.md` to a new version heading.
2. Set `<VersionPrefix>` in `Directory.Build.props`.
3. Commit, then push a tag such as `v1.0.1`. The Release workflow builds, tests and publishes. Versions
   starting with `0.` are published as pre-releases, all others as stable releases.
4. Download statistics: the live page https://drakey83.github.io/launchbox-monitor-picker/ (from
   `docs/index.html`, published by GitHub Pages), or `./build/download-stats.ps1` for downloads per release from GitHub's own counters (installer,
   portable zip, and roughly how many were in-app updates). The app itself sends nothing.
