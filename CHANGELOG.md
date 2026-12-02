# Changelog

All notable changes to this project are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.0.1] - 2026-12-01

### Fixed

- **eXo Windows 9x games opened on the main screen.** eXo's Windows 9x launcher starts DOSBox-X with
  `start` and ends while Windows 98 is still booting, so LaunchBox reported the game as exited before
  its window appeared and the app stopped routing it. When LaunchBox reports an exit while processes
  the launch started are still running, the app now keeps following them and routes the emulator's
  window as usual; the session ends when they close. A leftover process that never shows a window is
  let go after the window search timeout. This applies to any launcher that hands off and exits early.
- **ScummVM games ended up as a small window on the game monitor instead of fullscreen.** With eXo's
  fullscreen setting, ScummVM goes fullscreen by itself, also when it closes its launcher and opens
  the game in a new window. The app sent Alt+Enter to that new window, which toggled ScummVM's
  fullscreen off (ScummVM then also saved `fullscreen=false`). The fullscreen hotkey is no longer sent
  to an emulator that went fullscreen by itself earlier in the same game, and otherwise only after
  the window has stayed windowed on the game monitor for 1.5 seconds.
- **DREAMM games whose own saved setting is windowed stayed in a window with a title bar.** DREAMM keeps
  a fullscreen setting per game that wins over eXo's `-option window/fullscreen=true` (Day of the
  Tentacle, Loom and others are windowed in eXo's own DREAMM configuration). Its window, kept on the
  game monitor by the creation hook, was exactly the monitor's size, and the app took that for
  fullscreen. Fullscreen now means covering the monitor *without a frame*; a framed window is made
  fullscreen with the emulator's own hotkey (or borderless). This applies to every emulator.
- **86Box and PCBox were stretched instead of fullscreen**, with their menu bar and status bar on the
  game monitor and the picture shrinking whenever Windows 98 changed resolution. They now use their
  own fullscreen (Ctrl+Alt+PgUp), which scales the guest screen to the game monitor. PCBox's
  "Entering fullscreen mode" notice, which it shows on every eXo launch, is confirmed automatically
  (only that notice, only right after the hotkey).

### Added

- **Launch harness** (`tools/LaunchHarness`, for developers): launches games the way LaunchBox and
  the plugin do, against the running app, and records where every window ends up, with a screenshot of
  the game monitor. Used to check all 31 eXo emulator builds; see its README.

## [1.0.0] - 2026-11-30

First stable release.

LaunchBox Monitor Picker opens LaunchBox (or Big Box) on one monitor and every game you launch on
another, such as a CRT, fullscreen and above that monitor's taskbar, for eXoDOS, the other eXo
collections and any LaunchBox platform and emulator. What 1.0 does:

- **Games open only on the game monitor**, never on the main screen first, through a window-creation
  hook scoped to the game LaunchBox starts (since 0.3.0; it replaced the primary-display switch, which
  rearranged other windows on multi-monitor setups and is now an experimental option, off by default).
- **Fullscreen is redirected to the game monitor**: DOSBox's own fullscreen (eXo's default) becomes a
  borderless window covering the game monitor, at its resolution; the main screen's resolution and
  layout are never touched.
- **Everything is restored when the game exits**, including after a crash (display changes are
  journaled).
- **Per-platform and per-game overrides** (game monitor, LaunchBox monitor, a specific monitor, or
  don't move; windowed or fullscreen), plus emulator rules.
- **Starts with LaunchBox** through the plugin, lives in the tray, and finds every LaunchBox install,
  including one per eXo collection.
- **In-app updater** that checks the installer against the release's SHA-256 checksum and also updates
  the LaunchBox plugin without closing LaunchBox.

Headline fixes on the way to 1.0:

- **Stutter in routed DOSBox games (0.4.12).** The app re-read every display mode of every monitor
  twice per 150 ms while a game ran, holding the display lock the mouse cursor needs. Measured in
  Quest for Glory I's character selection with constant mouse movement: emulator stalls over 5 ms
  dropped from 344–460 to 3–11 per 10 seconds, sound dropouts from 53–61 to 0–1.
- **Games no longer appear on the main screen first (0.3.0)**, and DOSBox fullscreen on a secondary
  monitor is no longer black (0.3.1).

### Fixed

- **The plugin now loads in every LaunchBox from 11.x to 14.x.** It runs inside LaunchBox's own
  process, and up to 0.4.13 it was built for .NET 8, so LaunchBox versions on older .NET (11.x on
  .NET Core 3.1, 12.x–13.1x on .NET 6) could not load it and games in those collections (for example
  eXoWin3x, eXoScummVM, eXoDREAMM) were not routed. The plugin now targets .NET Core 3.1, which every
  LaunchBox version can load. A new test checks the plugin against the real runtime of each installed
  LaunchBox.
- The plugin loader in LaunchBox's Plugins folder is now version 1.1.0, so the app replaces the old
  .NET 8 loader (1.0.0) in every LaunchBox the next time that LaunchBox is closed.

### Changed

- Built with the .NET 10 SDK; the app targets .NET 10 (still self-contained, nothing to install).
- Per-monitor DPI awareness is set in code at startup instead of in the app manifest (same effect).

## [0.4.13] - 2026-11-30

### Changed

- The game measurements added while hunting the stutter are now a setting, **Measure DOSBox games
  while they run** (Settings → General, off by default). When it is off, the hook installs none of
  its measuring parts and writes nothing.
- Documentation brought up to date: how fullscreen on the game monitor works, eXo tips, the
  monitor-scan fix, how to report stutter, and the experimental primary-display switch (off by
  default). New screenshots.

## [0.4.12] - 2026-11-30

### Fixed

- **The real cause of DOSBox games stuttering (music and game speed) while routed.** While a game
  ran, the app re-read the full monitor setup, including every display mode of every monitor,
  twice per check, every 150 ms. With five monitors that is about 600 driver calls taking 30–60 ms,
  under the display lock the mouse cursor also needs, so the game froze whenever the mouse moved.
  The monitor setup is now kept and only re-read when the layout or a resolution actually changes
  (checked cheaply), or every 5 minutes. Measured in Quest for Glory's character selection with
  constant mouse movement: freezes over 5 ms dropped from 344–460 to 3–11 per 10 seconds, sound
  dropouts from 53–61 to 0–1.
- 0.4.11's change (not passing mouse events to other programs' hooks) turned out not to be the cause;
  it stays because it is harmless and matches exclusive fullscreen.

## [0.4.11] - 2026-11-30

### Fixed

- **DOSBox games stuttering (music and game speed) on the game monitor.** Found with the stall
  sampler: as a window, DOSBox's SDL 1.2 reads the mouse through DirectInput in shared mode, and
  DirectInput's mouse hook handed every mouse event on to every other program's mouse hook from
  DOSBox's main thread, waiting for each (up to ~120 ms at a time). While the game has focus, mouse
  events are now kept from other programs' hooks, the same as in exclusive fullscreen (where the
  stutter never happened). Keyboard and background behaviour are unchanged. See
  docs/known-limitations.md.

## [0.4.10] - 2026-11-30

### Added

- A stall sampler for DOSBox games: while DOSBox is stuck in its input check for more than 4 ms,
  `game-timing.log` records which module and function it is stuck in (and its callers). 0.4.9's log
  showed the stall is not in window messages, so this finds where it is.
- Every window message is now counted, not only slow ones, with the total time per message.

## [0.4.9] - 2026-11-30

### Added

- `game-timing.log` names the window messages that hold DOSBox up (over 5 ms), split into time spent
  fetching, waiting for and handling them. 0.4.8's log showed DOSBox freezing for up to 170 ms while
  handling window messages when it runs as a window on the game monitor.

## [0.4.8] - 2026-11-30

### Changed

- The game monitor's size, which the hook reports to games that ask for "the screen size", is now
  cached instead of read from the graphics driver on every request.

### Added

- `game-timing.log` also records the time DOSBox spends handling window messages, how often games
  ask for the screen size, and how long the driver lookups take. Used to find the stutter that
  appears only while the app routes a DOSBox game.

## [0.4.7] - 2026-11-30

### Added

- `game-timing.log` also records where a DOSBox game loses time, every 10 seconds: how often the
  emulator checks for input (about 1000 times a second when healthy), its stalls over 20 ms, sleeps
  that overran, waits for the sound lock, and on the sound side the buffers delivered, dropouts
  (silence right after sound) and late buffers. Measurements only; the game is not changed.

## [0.4.6] - 2026-11-30

### Fixed

- **DOSBox games stuttering (music and game speed) on the game monitor.** DOSBox emulates, plays
  sound and draws on one thread, and with vsync on it waited for the game monitor's next refresh
  before every frame (up to about 12 ms at 85 Hz). With eXo's small sound buffers that held up the
  whole emulator. Vsync is now turned off for DOSBox's OpenGL output; the window is always drawn
  through Windows' compositor, so this cannot cause tearing.

### Added

- `game-timing.log` in the log folder: every 10 seconds of a DOSBox game, the frames drawn, the
  worst gap between frames, the number of gaps over 25 ms and the time spent waiting for the screen.
  Hitching can be measured instead of guessed.

## [0.4.5] - 2026-11-30

### Fixed

- **Updating from 0.4.3 or older failed while a game's console window was still open in Windows
  Terminal** (or another program still had the window hook loaded). The installer now moves the
  locked hook files aside, which Windows allows even while they are loaded, and installs the new ones
  under their normal names. The leftovers are removed by a later update.

## [0.4.4] - 2026-11-30

### Fixed

- **Updates could fail without saying so.** Windows keeps the window hook loaded in programs where
  it acted (the eXo console window in Windows Terminal), which locked the file in the install folder,
  so the installer could not replace it and the old version kept running. The hook now runs from a
  private copy (`%LOCALAPPDATA%\LaunchBoxMonitorPicker\hook-cache`), so the install folder is never
  locked.
- The installer no longer tries to close other programs during an update.
- If an update does not install, the app now says so after it restarts.

## [0.4.3] - 2026-11-30

### Fixed

- **Stuttering sound in DOSBox games while playing.** The window-creation hook stayed installed for
  the whole game. eXo's DOSBox is 32-bit, and Windows sends every mouse and keyboard event of a
  32-bit program through the 64-bit hook's process (and the other way round), which held DOSBox up
  while you played. The hook is now removed 3 seconds after the game is on the game monitor. The game
  keeps placing its own windows on the game monitor without it, and the hook comes back if the
  game's window closes and a new one is expected.
- **The game monitor's taskbar showing over fullscreen games** (Quest for Glory I). DOSBox makes its
  window "not topmost" whenever the game changes video mode; it now stays above the taskbar.

### Changed

- The README says openly that the app is written with AI help.

## [0.4.2] - 2026-11-30

### Fixed

- Settings → LaunchBox: the install buttons no longer stretch and overlap the eXo DOSBox
  fullscreen/windowed button. The eXo switch now has its own line in each card.

## [0.4.1] - 2026-11-30

### Fixed

- The plugin loader is recognised as up to date by its version, not its exact bytes, so the app no
  longer swaps it in LaunchBox's Plugins folder just because it was built on another machine.

## [0.4.0] - 2026-11-30

### Changed

- **Updating the app now updates the LaunchBox plugin too, without closing LaunchBox.** The file in
  LaunchBox's Plugins folder is now a small loader that stays the same in every release. It loads
  the real plugin from the app's own folder into memory, so the file is never locked. After an
  update, the next game you launch already uses the new plugin, even if LaunchBox stayed open.
  - This release still has to swap the plugin in LaunchBox's Plugins folder one last time. The app
    does that by itself the next time you close LaunchBox.
- The app's log shows which plugin version sent each launch, and the loader keeps its own short
  log (`plugin-loader.log`) in the same folder.

## [0.3.1] - 2026-11-29

### Fixed

- **eXo games in DOSBox fullscreen showed a black screen on the game monitor,** or flashed parts of
  the game. SDL 1.2's fullscreen (DOSBox 0.74, ECE and other forks) only works on the primary display.
  The hook now turns a fullscreen request into a borderless window covering the game monitor at the
  resolution the game asked for. DOSBox still runs "fullscreen" and fills the CRT, through the drawing
  path that works on any monitor.
- OpenGL output (eXo's default) stayed black when its window covered the monitor exactly: Windows
  switches such windows to a direct presentation path, which SDL 1.2 OpenGL does not survive on a
  secondary monitor. The window is one pixel shorter, so it is composed normally. Verified by
  capturing the CRT through Desktop Duplication: surface, overlay, OpenGL, OpenGL-nb and DirectDraw
  output all show the game full-screen on the CRT.

## [0.3.0] - 2026-11-29

### Added

- **Games open only on the game monitor, never on any other screen, not even for a frame.** A small
  native window-creation hook (32-bit and 64-bit) is active while a game starts and runs. It only
  touches the processes LaunchBox starts for that game, which the plugin marks, plus the game's own
  console window:
  - every window the game creates is created on the game monitor;
  - any move the game makes is kept on the game monitor;
  - the emulator's own fullscreen is redirected to the game monitor, so eXo's DOSBox fullscreen setting
    works on the CRT and the main screen's resolution is never touched;
  - the eXo console window opens on the game monitor too.

  Verified with a recorder that logs every window event. Zero events off the game monitor for a real
  eXoDOS game with eXo's fullscreen setting, and for DOSBox 0.74, ECE, Staging, DOSBox-X, ScummVM,
  DREAMM and 86Box.
- Emulators that read SDL position hints are also told to open on the game monitor.
- eXo collections show their DOSBox fullscreen/windowed setting in Settings → LaunchBox, with the
  same switch as eXo's setup.

### Changed

- No display layout changes are used; the experimental primary-display switch stays off by default.

## [0.2.2] - 2026-11-29

### Fixed

- **The app could freeze when a game started.** The routing tick and the tray icon deadlocked, so the
  game was never placed and the display layout was not restored on exit. Locking was redesigned so
  the tray never waits on window or display work, and window titles are now read without sending
  messages to any window. Regression tests reproduce the freeze.
- A game that switches itself to fullscreen on the main screen after being placed is brought back to
  the game monitor. eXo's DOSBox does this a few seconds after it starts.

### Changed

- **The "make the game monitor the primary display" switch is now off by default and marked
  experimental.** With it on, Windows rearranged other windows during the game: LaunchBox was
  moved onto the CRT and shrunk, and the game was pushed off screen. With it off, the display layout
  is never changed. Games are moved onto the game monitor as soon as they appear, so they can be
  visible on the main screen for a moment first.

## [0.2.1] - 2026-11-29

### Fixed

- The app now starts with LaunchBox even if its registry entry is missing or out of date: the plugin
  falls back to the installer's default folder.
- After an update, the plugin copy in each LaunchBox is refreshed automatically once that LaunchBox
  is closed. LaunchBox locks the file while it runs.
- Settings: the "Wait for the game window up to" label was cut off.
- Settings now show `%APPDATA%\...` paths instead of the full user profile path.
- The privacy text in Settings now mentions the update check.

### Added

- Screenshots in the README.

## [0.2.0] - 2026-11-29

### Added

- **Starts automatically with LaunchBox.** The plugin starts the app in the tray whenever LaunchBox
  or Big Box starts. If the app was closed, launching a game starts it again, and that game is
  still routed (the launch waits up to 3 s). The setting "Start automatically when LaunchBox
  starts" is on by default. "Start with Windows" is still available.
- When LaunchBox or Big Box starts, the app moves it to the frontend monitor, even if you opened it
  directly rather than from the tray.
- **Check for updates** in Settings → About and in the tray menu. It checks GitHub Releases only
  when you click it, downloads the installer, verifies it against the release's `SHA256SUMS.txt`,
  installs it silently and restarts the app. Portable copies get a link to the new zip instead.
- Releases now include `SHA256SUMS.txt`.

## [0.1.0] - 2026-11-29

### Added

- A LaunchBox plugin that forwards game launch and exit events to the app over a local,
  current-user-only named pipe.
- Games open directly on the chosen game monitor. It temporarily becomes the Windows primary
  display while a game runs, and the saved layout is restored on exit, after a crash and on reboot.
- Fullscreen on the game monitor:
  - the emulator's own fullscreen where it follows the window (DOSBox Staging, DOSBox-X, ScummVM,
    DREAMM);
  - borderless fullscreen for everything else;
  - centred with a black backdrop for emulators that refuse to be resized (SDL 1.2 DOSBox builds).

  Fullscreen games cover that monitor's taskbar.
- Works with any emulator LaunchBox can launch, including eXo's `.bat` launch chains. Built-in rules
  cover DOSBox 0.74, ECE, Staging, DOSBox-X, ScummVM, RetroArch, MAME, 86Box, PCBox and DREAMM.
- Other windows that Windows moves during the display change are put back afterwards.
- Optional resolution and refresh switch for the game monitor while a game runs. Off by default,
  journaled, and restored even after a crash.
- First-run wizard: every detected monitor, a layout preview, Test buttons, a likely-CRT hint
  (never auto-selected), LaunchBox discovery and plugin install.
- Settings: monitors, LaunchBox installs and the plugin, per-platform and per-game overrides,
  custom emulator rules, start with Windows, debug logging.
- Tray menu: Start LaunchBox, Open Settings, Pause/Resume Routing, Open Log Folder, Exit.
- Monitors are identified by device path and EDID, with a fallback to the primary monitor and a
  notification when the game monitor is missing.
- Rolling log files in `%APPDATA%\LaunchBoxMonitorPicker\logs`.
- CI on Windows; an Inno Setup installer and a portable zip on tagged releases.

[Unreleased]: https://github.com/Drakey83/launchbox-monitor-picker/compare/v1.0.0...HEAD
[1.0.0]: https://github.com/Drakey83/launchbox-monitor-picker/releases/tag/v1.0.0
[0.4.13]: https://github.com/Drakey83/launchbox-monitor-picker/releases/tag/v0.4.13
[0.4.12]: https://github.com/Drakey83/launchbox-monitor-picker/releases/tag/v0.4.12
[0.4.11]: https://github.com/Drakey83/launchbox-monitor-picker/releases/tag/v0.4.11
[0.4.10]: https://github.com/Drakey83/launchbox-monitor-picker/releases/tag/v0.4.10
[0.4.9]: https://github.com/Drakey83/launchbox-monitor-picker/releases/tag/v0.4.9
[0.4.8]: https://github.com/Drakey83/launchbox-monitor-picker/releases/tag/v0.4.8
[0.4.7]: https://github.com/Drakey83/launchbox-monitor-picker/releases/tag/v0.4.7
[0.4.6]: https://github.com/Drakey83/launchbox-monitor-picker/releases/tag/v0.4.6
[0.4.5]: https://github.com/Drakey83/launchbox-monitor-picker/releases/tag/v0.4.5
[0.4.4]: https://github.com/Drakey83/launchbox-monitor-picker/releases/tag/v0.4.4
[0.4.3]: https://github.com/Drakey83/launchbox-monitor-picker/releases/tag/v0.4.3
[0.4.2]: https://github.com/Drakey83/launchbox-monitor-picker/releases/tag/v0.4.2
[0.4.1]: https://github.com/Drakey83/launchbox-monitor-picker/releases/tag/v0.4.1
[0.4.0]: https://github.com/Drakey83/launchbox-monitor-picker/releases/tag/v0.4.0
[0.3.1]: https://github.com/Drakey83/launchbox-monitor-picker/releases/tag/v0.3.1
[0.3.0]: https://github.com/Drakey83/launchbox-monitor-picker/releases/tag/v0.3.0
[0.2.2]: https://github.com/Drakey83/launchbox-monitor-picker/releases/tag/v0.2.2
[0.2.1]: https://github.com/Drakey83/launchbox-monitor-picker/releases/tag/v0.2.1
[0.2.0]: https://github.com/Drakey83/launchbox-monitor-picker/releases/tag/v0.2.0
[0.1.0]: https://github.com/Drakey83/launchbox-monitor-picker/releases/tag/v0.1.0
