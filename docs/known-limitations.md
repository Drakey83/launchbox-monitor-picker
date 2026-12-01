# Known limitations

Each entry below is something the brief asked for, or that users would expect, that cannot be
done fully with the LaunchBox plugin API or the Win32 APIs as they exist. Each one says what was
tried and what the app does instead.

## SDL 1.2 emulators cannot be resized by another program

**Affects:** DOSBox 0.74, DOSBox ECE, SVN-Daum, GunStick, `tc_dosbox`, DOSBox-X SDL1 builds, and
other SDL 1.2 forks. These are most eXoDOS games.

**What was tried:**

- Borderless resizing with `SetWindowPos`. SDL 1.2 pins a non-resizable window's size to its video
  surface, so the window snaps back. This was observed on eXo's DOSBox 0.74: it stays at 640x400.
- The emulator's own fullscreen (Alt+Enter). In SDL 1.2 on Windows this always uses the primary
  display.

**What the app does:**

- In fullscreen (eXo's default), the window-creation hook turns DOSBox's fullscreen request into a
  borderless window that covers the game monitor at its resolution, so the game fills the monitor
  (since 0.3.1). DOSBox still believes it is fullscreen.
- In windowed mode, the window is centred on the game monitor with a black, click-through
  backdrop, so it looks fullscreen, letterboxed.
- For a bigger windowed picture, pick a larger window size in eXo's setup, or enable the game
  monitor resolution switch (for example 640x480).

## Opening games directly on the game monitor (solved in 0.3.0)

**Why:** emulators decide where to open before any outside program can react, and almost all of
them use the primary display. Moving the window afterwards can't stop it from briefly appearing
on the main screen. The plugin API can't intercept window creation either, and injecting code
into emulators is out of scope.

**What happened with the primary-display switch (0.2.0-0.2.1, on by default then):** on a real
5-monitor machine, Windows rearranged other windows for the whole time the game monitor was primary.
LaunchBox was moved onto the CRT and shrunk, and DOSBox was pushed to a position on no screen while
the black backdrop covered the CRT. Windows re-applies its remembered window positions whenever the
layout changes, so this cannot be made reliable. **From 0.2.2 the switch is off by default and
marked experimental.**

**What the app does instead (0.3.0):** a window-creation hook. Windows are *created* on the game
monitor, moves are kept on it, and fullscreen is redirected to it. A strict recorder found zero
window events off the game monitor across eXoDOS (DOSBox 0.74 in eXo's fullscreen mode), DOSBox ECE,
Staging, DOSBox-X, ScummVM, DREAMM and 86Box. See docs/decision-launch-detection.md.

Remaining edge cases:

- If Windows Terminal is set to open new consoles as **tabs in an existing window**, an eXo console
  can only appear in that existing window, wherever it is. The default ("new window") is placed on
  the game monitor.
- Emulators that bypass the Windows calls the hook redirects are still moved by the app after they
  open. None of the emulators eXo ships do this.

**If you turn the experimental switch on anyway:**

- It makes the game monitor primary just before LaunchBox starts the game. The plugin waits for
  this, up to 4 seconds, and only while the app is running.
- It restores the saved layout when the game exits.
- The change is temporary. It is not saved to Windows' display database, and a journal undoes it
  after a crash.

**Side effects:**

- Explorer moves the taskbars and desktop icons to the game monitor while the game runs, then moves
  them back.
- Windows may rearrange other windows during the switch. The app records them first and puts them
  back afterwards. Windows hidden by Windows itself (cloaked Store-app frames) are left alone.
- The screens may blink once at launch and once at exit.

**Turning it off:** Settings → General. With it off, games open where the emulator puts them and
are moved onto the game monitor a moment later.

## Fullscreen on the "wrong" monitor before the window is found

**Affects:** an emulator that starts in exclusive fullscreen on another monitor. This only happens
with the primary-display switch turned off.

**What the app does:** it sends the emulator's fullscreen hotkey (for example Alt+Enter) to leave
fullscreen, moves the window, then goes fullscreen again or uses borderless. Keys can only be sent
to the foreground window. If Windows refuses to bring the game to the foreground, borderless is
used instead.

## The plugin API does not identify the game's process or window

**What was tried:** `IGameLaunchingPlugin` (LaunchBox 14.1). It passes the game, additional app and
emulator, but no process ID or window handle.

**What the app does:** it tracks every process created under the LaunchBox process from the moment
of launch, including through eXo's `cmd.exe` batch chains, and picks the main window by emulator
rules, window class and size. See `docs/decision-launch-detection.md`.

## Plugin target framework

The app is built for .NET 10 and ships self-contained, so nobody installs a .NET runtime for it.

The plugin is different: it runs inside LaunchBox's own process, on whatever .NET that LaunchBox
version runs on, and eXo collections ship different LaunchBox versions:

| LaunchBox | Runs on | Example |
|---|---|---|
| 11.x | .NET Core 3.1 (installed runtime) | eXoWin3x (11.9) |
| 12.x – 13.1x | .NET 6 | eXoDREAMM (13.15), eXoScummVM (13.11) |
| 13.2x | .NET 9 | eXoWin9x (13.24) |
| 14.x | .NET 10 | eXoDOS (14.1) |

An assembly built for an older .NET loads in every newer one, but one built for a newer .NET does
not load in an older one at all. So the plugin's three assemblies (loader, runtime, and the
compile-time stub of LaunchBox's API) target **.NET Core 3.1** and work in every LaunchBox above.
Up to 0.4.13 they targeted .NET 8, so the plugin did not load in LaunchBox 13.1x and older, and games
in those collections were not routed.

.NET Core 3.1 is out of support. That only matters for building: the SDK's end-of-life check is turned
off for those three projects on purpose (`CheckEolTargetFramework`), and they use a few small
replacements for newer APIs (`src/Shared`). A test (`LaunchBoxRuntimeCompatibilityTests`) checks every
framework type and member the plugin uses against the real runtime of each LaunchBox installed on the
build machine.

## Big Box

Big Box has its own monitor setting (`BigBoxSettings.xml`). The app moves the Big Box window to the
frontend monitor once, after it starts, but Big Box may move itself back on the next start. For Big
Box, set its monitor in Big Box Options → Display as well.

## Display-mode switching depends on the driver

The resolution switch tests the mode first (`CDS_TEST`) and skips modes the driver refuses. Some
CRTs need custom resolutions (CRU, CRT Emudriver) before low modes such as 320x240 or 640x480 at
60 Hz are offered.

## Games launched outside LaunchBox

Only launches that go through LaunchBox with the plugin installed are routed. Running an emulator
directly is not detected. This is by design: without the plugin there is no reliable way to tell a
game from any other program.

## Updates need GitHub to be reachable

The in-app updater reads the public release list from GitHub without signing in. If GitHub can't be
reached (offline, blocked by a firewall), **Check for updates** says so; download new versions from
the Releases page instead. Version 0.1.0 has no updater, so install a later version by hand once.

## The plugin can only start the app once it has been run

The plugin finds the app through `HKCU\Software\LaunchBoxMonitorPicker\ExePath`. The installer
writes this value, and the app writes it every time it starts. A portable copy must therefore be
started once by hand, or the plugin cannot find it. If a portable copy is moved, start it again
from its new location.

## Other programs' mouse hooks while a DOSBox game has focus

eXo's DOSBox (SDL 1.2) reads the mouse through DirectInput, which installs a mouse hook. While a routed
SDL 1.2 game has focus, that hook does not hand mouse events on to other programs' mouse hooks, the
same as DirectInput's exclusive mode in real fullscreen. Programs that watch the mouse with a global
hook (for example a dock that magnifies under the cursor) do not see mouse movement until you switch
away from the game. Keyboard hooks are not affected.

This was added in 0.4.11 while hunting the stutter. It turned out not to be the cause (that was the
monitor scan below, fixed in 0.4.12); it stays because it is harmless and matches fullscreen.

## Many monitors and monitor scans (fixed in 0.4.12)

Reading the full monitor setup (names from DisplayConfig and every display mode of every monitor)
goes through the graphics driver under Windows' display lock, which the mouse cursor also needs. On a
five-monitor PC with ~600 modes one scan takes 30–60 ms. Up to 0.4.11 the app did this twice every
150 ms while a game ran, which froze DOSBox games whenever the mouse moved. The scan is now done once
and repeated only when the display layout changes (or every 5 minutes). If a game ever stutters only
while routed, turn on **Measure DOSBox games while they run** and attach `game-timing.log` to a bug
report.
