# Contributing

Thanks for helping. Bug reports with a log file attached are the most useful contribution of all.

## Reporting a bug

1. In Settings → General, turn on **Detailed (debug) logging**.
2. Reproduce the problem.
3. Open a [bug report](https://github.com/Drakey83/launchbox-monitor-picker/issues/new?template=bug_report.yml).
   Attach the newest file from `%APPDATA%\LaunchBoxMonitorPicker\logs` (tray → **Open Log Folder**).
   Say which game, collection and emulator it was, and describe your monitors.

## Development

- Windows 10 or 11, .NET 8 SDK. Visual Studio 2022, Rider and VS Code all work.
- `dotnet build -c Release` builds everything with warnings treated as errors, as CI does.
- `dotnet test -c Release` runs all tests.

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
3. Commit, then push a tag such as `v0.2.0`. The Release workflow builds, tests and publishes.
