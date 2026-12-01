# Decision record: how game launches are detected and routed

Status: **Accepted** (2026-11-29)

## Context

LaunchBox Monitor Picker has to notice when LaunchBox launches a game, find the
emulator window that game opens, and move it to the user's game monitor. It then
has to notice when the game exits and undo whatever it changed. It must work for
eXoDOS and every other eXo collection, and for anything else LaunchBox can launch.

### What was checked before choosing

**LaunchBox plugin API.** I read the API from `Unbroken.LaunchBox.Plugins.dll`
14.1.0.5 (the copy that ships with eXoDOS) by reflection, and checked it against
the docs at pluginapi.launchbox-app.com.

- `IGameLaunchingPlugin` has three methods:
  - `OnBeforeGameLaunching(IGame game, IAdditionalApplication app, IEmulator emulator)`
  - `OnAfterGameLaunched(IGame game, IAdditionalApplication app, IEmulator emulator)`
  - `OnGameExited()`
- `IGame` exposes `Id`, `Title`, `Platform`, `ApplicationPath` and `EmulatorId`.
- `ISystemEventsPlugin.OnEventRaised(string)` raises `GameStarting` and
  `GameExited`. These carry no game details.
- **The API does not expose the launched process, its PID or its window handle.**
  A plugin learns *that* a game launched and *which* game it is. It does not
  learn *which window* belongs to that game.

**.NET version.** LaunchBox 14.1 runs on .NET 10. `LaunchBox.runtimeconfig.json`
declares `"tfm": "net10.0"`, and `Unbroken.LaunchBox.Plugins.dll` targets
`.NETCoreApp,Version=v10.0`. The eXo collections' own `eXoPlugin.dll` targets
.NET 6 and loads fine, so LaunchBox loads plugins built for older .NET runtimes.
See "Plugin target framework" below for what this project targets and why.

**How eXo launches games.** In every eXo collection (eXoDOS, eXoWin3x, eXoWin9x,
eXoScummVM, eXoDREAMM), each game's `ApplicationPath` is a per-game `.bat` file.
`<Emulator>` and `UseDosBox` are empty or false, and `Emulators.xml` is empty.
The `.bat` file:

1. runs `util\setconsole.exe /minimize`, which minimizes its own console window,
2. calls `util\launch.bat` (or `9xlaunch*.bat`, etc.),
3. which picks a DOSBox build per game (`DOSBox.exe` 0.74, `ece4*`, `staging0.8x`,
   `x`/`x2` (DOSBox-X), `tc_dosbox`, ...) or ScummVM, 86Box, PCBox or DREAMM,
4. and finally starts it, for example
   `".\emulators\dosbox\%dosbox%" -conf "%var%\dosbox.conf" -conf ".\emulators\dosbox\options.conf"`.

Fullscreen and windowed are set globally by eXo's setup, which rewrites
`options.conf` (`fullscreen=true|false`). A user's per-game `dosbox.conf` can
override that.

Consequences:

- The emulator is a **grandchild or later** of LaunchBox
  (LaunchBox → cmd.exe → cmd.exe → dosbox.exe). It is never a direct child.
- The launcher may end before the game does. eXoWin9x's `9xlaunch.bat` runs
  `start "" ".\emulators\dosbox\x98\dosbox-x.exe" ...` and exits while Windows 98
  is still booting, so LaunchBox's "game exited" event arrives before the
  emulator has a window. That event therefore ends a session only when nothing
  the launch started is still running; otherwise the session follows the
  remaining processes (1.0.1).
- Some games show a console prompt first (install, language or option menus)
  before the emulator window opens.
- One machine can hold **several LaunchBox installs**, one per eXo collection.
  This machine has five, under `E:\eXoDOS\*`.

**How each emulator family handles monitors and fullscreen.**

| Family | Fullscreen behaviour relevant to monitors |
|---|---|
| DOSBox 0.74 / ECE / most forks (SDL 1.2) | `fullscreen=true` always uses the **primary** monitor. SDL 1.2 has no display-selection option on Windows. Alt+Enter toggles. |
| DOSBox Staging (SDL 2) | Fullscreen goes to the display the window is on. Alt+Enter toggles. |
| DOSBox-X (SDL 2 builds) | Same as Staging. Alt+Enter toggles. |
| ScummVM (SDL 2) | Goes fullscreen on the display the window is on. Alt+Enter toggles. |
| RetroArch | `video_monitor_index` selects the monitor (0 = automatic). The fullscreen toggle hotkey defaults to F. |
| MAME | `-screen` selects the monitor. Alt+Enter toggles windowed mode. |
| 86Box / PCBox (Qt) | Fullscreen goes to the monitor the main window is on. The toggle is Ctrl+Alt+PgUp. |
| DREAMM | Goes fullscreen on the display the window is on. Alt+Enter toggles. |

The only way to reliably pick a display through the emulator's own settings is
to edit eXo's per-game `.bat` or `.conf` files, or eXo's global `options.conf`.
eXo owns those files and rewrites them on update. Editing them would be invasive
and would not survive updates. SDL 1.2 builds have no such setting at all.

## Options considered

### (a) LaunchBox plugin only (`IGameLaunchingPlugin`)

- ✅ Exact launch and exit timing, plus game ID, platform and title, which
  per-game and per-platform overrides need.
- ❌ Cannot identify the emulator window. The API gives no PID or handle, and
  the emulator is a grandchild started through batch files.
- ❌ Doing the window search inside LaunchBox's process risks delaying or
  freezing LaunchBox, and any bug crashes LaunchBox itself.
- ❌ Cannot start LaunchBox on the frontend monitor, because the plugin only
  exists once LaunchBox is already running.

### (b) Standalone watcher only

- ✅ Can see processes and windows, move them, and start LaunchBox.
- ✅ Survives LaunchBox updates because it uses no LaunchBox API.
- ❌ Has to guess which game launched. It would read the `.bat` path off a cmd.exe
  command line and map it back to a game, which is fragile. Per-game overrides
  would be unreliable.
- ❌ Has to guess when a launch starts. Every child process of LaunchBox looks
  like a launch, including updaters, the media scraper and DOSBox setup tools.
  Exit detection has the same problem.

### (c) Thin plugin plus helper process ← chosen

- The plugin does nothing but send a small JSON message over a local named pipe
  on `OnBeforeGameLaunching`, `OnAfterGameLaunched` and `OnGameExited`. The
  message holds the event, game ID, title, platform, application path, emulator
  title, LaunchBox PID and LaunchBox folder. Sending is fire-and-forget on a
  thread-pool thread with a 250 ms connect timeout, and every exception is
  swallowed. **The plugin cannot block or delay a launch.** If the helper is not
  running, the game launches normally.
- The helper (the tray app) does all the real work out of process:
  - It tracks the process tree under that LaunchBox PID from the moment of the
    launch, and keeps tracking through cmd.exe hops even after a parent exits.
  - It waits for the emulator's main window, retrying until a timeout. It skips
    consoles, dialogs (`#32770`), tool windows, owned windows and tiny windows,
    and prefers known emulator executables and window classes.
  - It moves that window with `SetWindowPos(SWP_ASYNCWINDOWPOS)`, so a hung
    emulator can never block the helper. Each move is verified and retried a
    limited number of times.
  - It applies fullscreen using the emulator's own toggle where that toggle
    follows the window to its current monitor (the SDL 2 family). Otherwise it
    uses borderless fullscreen, sizing the window to fill the game monitor.
  - On exit it restores any display mode it changed. Mode changes are dynamic
    (not written to the registry) and journaled to disk, so they are restored
    even if the game or the helper crashes.
- ✅ Has both halves of the information: *which game* from the plugin, *which
  window* from the helper.
- ✅ Survives LaunchBox updates. The plugin uses only `IGameLaunchingPlugin` and
  three `IGame` / `IEmulator` string properties, which have been stable since
  LaunchBox 7, and it builds against a minimal reference stub (see below).
- ✅ Nothing heavy runs inside LaunchBox.
- ❌ Users have to install the plugin. The app does this for them: it detects
  every LaunchBox install and copies the plugin into each one's `Plugins` folder
  from the wizard or settings.

## Decision

**Option (c): a thin LaunchBox plugin plus the helper tray app.**

The plugin API cannot identify the emulator window, so a plugin-only design is
ruled out. A watcher-only design cannot reliably tell which game launched or
when, so per-game overrides and correct exit handling would be guesswork. The
record above shows both halves are needed, which is the case where the brief
allows building both.

### Plugin target framework

- LaunchBox 14.1 itself targets **.NET 10**, but older LaunchBox versions that eXo collections still
  ship run on .NET 9, .NET 6 and .NET Core 3.1 (LaunchBox 11.x).
- *(Updated for 1.0.0.)* The repository builds with the **.NET 10 SDK**. The app targets .NET 10; the
  plugin targets **.NET Core 3.1**, the oldest runtime of any supported LaunchBox, because:
  - .NET runs assemblies built for an older runtime inside a newer one (eXo's own plugin targets
    .NET 6 and loads in LaunchBox 14.1), but not the other way round;
  - up to 0.4.13 the plugin targeted .NET 8 and did not load in LaunchBox 13.1x and older.
- The plugin references only `System.*` and the LaunchBox plugin interfaces. See
  docs/known-limitations.md, "Plugin target framework".
- To compile without redistributing LaunchBox's proprietary DLL, the plugin
  references a small stub assembly named `Unbroken.LaunchBox.Plugins` (under
  `stubs/`). The stub declares only the interface members the plugin uses.
  - The real assembly is not strong-named (`PublicKeyToken=null`), so at runtime
    LaunchBox's own copy satisfies the reference.
  - The stub is never copied next to the plugin.
  - A test (`StubCompatibilityTests`) checks the stub against the real DLL
    whenever a LaunchBox install is present.
- Moving everything to `net10.0` is a one-line change in each project file once
  the .NET 10 SDK is installed. It is recorded in `known-limitations.md`.

### Consequences

- An IPC contract (`LaunchEventMessage`) is shared between the plugin and Core.
  The plugin compiles the same source file in as a linked file, so no extra DLLs
  load into LaunchBox.
- The pipe is created with `PipeOptions.CurrentUserOnly`, so other users on the
  machine cannot connect. Nothing goes over the network.
- Exit detection has two sources. One is the plugin's `OnGameExited`. The other
  is the helper seeing every tracked process gone, which matters because eXo's
  batch files can outlive the emulator, or the other way round. Restore runs on
  whichever comes first, and only once.

## Addendum (2026-11-29): games must open directly on the game monitor

Requirement added during development: the game must open **only** on the game monitor, never
appear on the main screen first and then move.

Moving the window after it appears, the original design, cannot meet this. Emulators choose their
monitor when they create their window, before an outside process can react. SDL 1.2 fullscreen
always uses the primary display. Options considered:

| Option | Verdict |
|---|---|
| Hook window creation (`SetWinEventHook`) and move or hide faster | Still a visible frame or two on the main screen, and nothing helps exclusive fullscreen. Rejected. |
| Inject a DLL or set SDL environment hints through the plugin | Invasive, emulator specific, no SDL 1.2 display selection on Windows. Rejected. |
| Edit eXo's per-game `.bat` or `.conf` files | Owned by eXo and overwritten by updates; doesn't cover other emulators. Rejected. |
| **Make the game monitor the primary display for the duration of the game** | Every emulator opens there on its own, including SDL 1.2 fullscreen. **Chosen.** |

How the chosen option works:

1. The plugin's `OnBeforeGameLaunching` now waits, bounded to 4 s, for the helper to acknowledge
   the event. The helper:
   - records the other windows' positions;
   - calls `SetDisplayConfig` **without** `SDC_SAVE_TO_DATABASE`, so the change is never saved and
     a reboot always undoes it;
   - writes a journal file;
   - applies the optional resolution switch;
   - and only then acknowledges.

   If the helper isn't running, the plugin's connect fails within 250 ms and the launch carries on
   normally.
2. On exit, crash or app exit, the saved layout is re-applied (`SDC_USE_DATABASE_CURRENT`). After
   1.5 s, other windows that Windows moved are put back.
3. Window moving remains as a safety net, and covers the case where this option is off.

Verified on the development machine (5 monitors, CRT left of and below the primary). For each of
eXo's DOSBox 0.74, DOSBox Staging, ScummVM and DREAMM:

- The window was first seen on the CRT, and none of about 400 position samples was outside it.
- The game ended up fullscreen or letterboxed over the CRT's taskbar.
- The layout was restored on exit.

This trades the brief "never block a launch" for a launch held for about a second. The brief allows
bounded waits ("every move must have a timeout"), and the user explicitly asked for this behaviour.
It is a setting, on by default. *(Superseded: it rearranged other windows on a real five-monitor
setup and has been off by default and marked experimental since 0.2.2; see Addendum 2.)*

## Addendum 2 (2026-11-29): window-creation hook instead of a primary-display switch

The primary-display switch (addendum 1) failed on a real 5-monitor machine. While it was active,
Windows rearranged other windows for the whole game: LaunchBox was moved onto the CRT, and DOSBox was
pushed off screen. It is now off by default. The requirement stays: **an eXo game never appears on any
screen but the game monitor**, not even for a frame, and the display layout is never changed.

| Option | Verdict |
|---|---|
| Move windows after they appear (any speed) | Always at least one frame on the main screen. Rejected. |
| SDL position hints only | Worked for windowed SDL 1.2 builds and Staging, but eXo's console and DOSBox's fullscreen still used the main screen. Kept as a harmless extra. |
| Switch eXo to windowed | Changes the user's eXo setting. DOSBox still created its first window at 0,0 on the main screen (about 120 ms). Rejected. |
| **Window-creation hook (WH_CBT) scoped to the game** | **Chosen.** |

How it works (native/hook, built for x86 and x64 because a hook DLL only loads into processes of the
same bitness):

- **Scope.** The app runs `lbmp_hookhost.exe` (x86 and x64) only while a game starts and runs. The
  hook DLL loads into GUI processes but does nothing unless the process inherited `LBMP_GAME_RECT`,
  which only the game's processes carry: the plugin sets it in LaunchBox just before the launch and
  removes it right after.
- **Creation.** `HCBT_CREATEWND` rewrites each top-level window's position, and size if it is too big,
  before the window exists. It is born on the game monitor.
- **Moves.** In the game process, the imports of `SetWindowPos` and `MoveWindow` are redirected, so
  moves keep the window on the game monitor. Subclassing was tried first and rejected: SDL 2 replaces
  window procedures after creation, which caused infinite recursion and crashed Staging, ScummVM and
  DREAMM.
- **Fullscreen.** `ChangeDisplaySettings*`, `EnumDisplaySettings*` and `GetSystemMetrics(SM_CX/CYSCREEN)`
  with no device (meaning the primary display) are redirected to the game monitor. DOSBox 0.74's
  "fullscreen at desktop resolution" (eXo's config) then happens on the CRT, at the CRT's resolution.
- **Console.** eXo's `.bat` console belongs to Windows Terminal or conhost, which don't inherit the
  game environment. While a game launches, the app publishes the game monitor in the shared block
  `Local\LBMP_LaunchTarget`, and console windows created then are placed and guarded on the game
  monitor while the session lasts.
- **Safety.** The DLL pins itself in any process where it redirected calls or subclassed a window, so
  removing the hook can never leave code pointing at an unloaded DLL. An early version without this
  crashed Windows Terminal, which the tests caught.

Verification: an unmarked observer process recorded every create, show and move event (with DWM
cloaking and layered alpha, to count only windows actually drawn).

- **eXoDOS:** a real game through LaunchBox's chain (new console, eXo fullscreen) plus the app gave
  11 drawn events, all on the CRT. The main display mode was unchanged and nothing crashed.
- **Other emulators:** DOSBox Staging, DOSBox-X, DOSBox ECE, ScummVM, DREAMM and 86Box each gave zero
  events off the CRT.

### Fullscreen rendering (0.3.1)

Window positions alone were not enough. Capturing what the CRT actually received (Desktop Duplication
of the CRT's output) showed DOSBox's fullscreen black on the game monitor. SDL 1.2's fullscreen path
assumes the primary display:

- OpenGL output stays black;
- surface and overlay output fail with "could not set fullscreen video mode".

The hook therefore redirects `SDL_SetVideoMode` imported from SDL.dll. A fullscreen request becomes a
borderless window (`SDL_NOFRAME`) of the requested size, placed on the game monitor. OpenGL windows are
made one pixel shorter than the monitor so Windows does not switch them to direct ("independent
flip") presentation, where SDL 1.2 OpenGL rendered nothing.

Verified for the surface, overlay, OpenGL, OpenGL-nb and DirectDraw outputs, and end to end through
the app with the real eXo launcher: the game fills the CRT over its taskbar, there are zero window
events off the CRT, and the main display mode is unchanged.

## Addendum 3 (2026-11-30): plugin loader, so updates never wait for LaunchBox to close

LaunchBox locks every DLL in its Plugins folder while it runs, and the app usually runs because
LaunchBox started it. So after an app update the old plugin stayed active until the user closed
LaunchBox, waited for the app to copy the new file, and opened LaunchBox again.

| Option | Verdict |
|---|---|
| Copy the plugin when LaunchBox closes (0.2.1 to 0.3.1) | Works, but the update only takes effect after a LaunchBox restart, and only if the app is still running when LaunchBox closes. |
| Shadow-copy the plugin inside the Plugins folder | LaunchBox scans that folder and would load both copies. Rejected. |
| **Fixed loader in Plugins, runtime in the app folder, loaded from memory** | **Chosen.** |

- `LaunchBoxMonitorPicker.LaunchBoxPlugin.dll` (the loader) is the only file in LaunchBox's Plugins
  folder. Its version is pinned to 1.0.0 and only bumped if the loader itself changes. The app compares
  that version (not the bytes, which differ between builds), so it never replaces the loader
  because of an app update.
- The loader finds the app through the registry entry the app writes on every start (falling back
  to the default install folder) and reads `plugin\LaunchBoxMonitorPicker.PluginRuntime.dll` into
  memory. The file is closed straight away, so the installer can replace it while LaunchBox runs.
- Each runtime version is loaded into its own `AssemblyLoadContext`. LaunchBox's plugin API resolves
  to the exact assembly the loader is bound to, so the runtime implements the same interfaces
  LaunchBox calls.
- A new version is picked up only in `OnBeforeGameLaunching`, when no launch is in progress (the old
  version's After/Exited calls have already run). A file that fails to load, for example half
  written mid-update, leaves the running version in place, and the loader tries again at the next launch.

## Addendum 4 (2026-11-30): stutter in routed DOSBox games, and how it was found

**Symptom:** music and game speed stuttered in eXo DOSBox games on the game monitor, worst while the
mouse moved (Quest for Glory I character selection). With routing paused (DOSBox fullscreen on the
primary display) it was smooth.

**Wrong turns, each ruled out by measurement:** the cross-bitness global hook (now removed shortly
after placement anyway), vsync (DOSBox waited ~0.1 ms per frame), the graphics adapter, timer
resolution and power throttling, window size, DirectInput's mouse hook (removing it broke the mouse
and did not remove the stalls).

**How it was found:** the hook gained optional measurements (now **Measure DOSBox games while they
run**, off by default): emulator input-check gaps, time inside window-message handling, sound
dropouts, and a sampler that records where the emulator thread is stuck. They showed the stalls inside
Windows' handling of WM_MOUSEMOVE. A controlled comparison in the same scene with the same mouse
input then showed the stalls only while the app was routing the game.

**Cause:** `GetMonitors()` enumerated every display mode of every monitor and queried DisplayConfig on
each call, and a running game session called it twice per 150 ms tick. On the five-monitor test PC
that is ~600 driver calls, 30–60 ms per scan, under the display lock the cursor needs.

**Fix (0.4.12):** `MonitorSnapshotCache` keeps the last scan and repeats it only when a cheap layout
signature (positions, work areas, current modes, ~0.05 ms) changes, or after 5 minutes. Result in the
same scene: 344–460 stalls over 5 ms per 10 s down to 3–11; sound dropouts 53–61 down to 0–1.
