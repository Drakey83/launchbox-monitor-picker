# Manual test checklist

Run this before each release, on real hardware. Unit tests cover the logic; this covers the parts
only real monitors and real emulators can show. Record the result, the date and the setup for
each item.

Before starting, open **Settings → General**, turn on **Detailed (debug) logging**, then use
**Open Log Folder**. Check the newest log after each test.

## 1. Fresh install

- [ ] Uninstall any previous version and delete `%APPDATA%\LaunchBoxMonitorPicker`.
- [ ] Run the installer. It needs no admin prompt, and the app starts at the end.
- [ ] The tray icon appears and the setup wizard opens.
- [ ] Every detected LaunchBox install is listed (on an eXo machine, one per collection).
- [ ] Finish installs the plugin into each ticked install. If LaunchBox is open, the wizard says to
      close it.
- [ ] `Plugins\LaunchBoxMonitorPicker\LaunchBoxMonitorPicker.LaunchBoxPlugin.dll` exists in each
      install.
- [ ] Repeat with the portable zip, unzipped to a folder with spaces in its path.

## 2. Wizard on a single-monitor machine

- [ ] One monitor is shown, with the right name, resolution and refresh rate.
- [ ] It is selected for both LaunchBox and Games, and Finish is enabled.
- [ ] No "likely CRT" hint appears.
- [ ] Test fills that monitor and closes on click or after 8 seconds.
- [ ] A launched game is moved and goes fullscreen on that monitor. No primary-display switch
      happens.

## 3. Wizard on a multi-monitor machine

- [ ] Every monitor is listed with its friendly name and mode. The layout preview matches the
      Windows display settings.
- [ ] LaunchBox defaults to the primary monitor. Games has no selection, and Finish stays disabled
      until one is chosen.
- [ ] A CRT, if present, is marked "likely CRT" but **not** selected.
- [ ] Test on each row fills exactly that physical monitor, including monitors left of or above
      the primary and monitors with a different DPI.
- [ ] Reopen Settings: the choices are kept. Re-plug a monitor into another port: the choice is
      still found.

## 4. Games open on the game monitor (main flow)

Watch the **main screen** closely during every launch: nothing from the game may appear there, not
for a moment. That includes the console window, the emulator window, and fullscreen mode changes.


- [ ] Start LaunchBox from the tray. It opens on the LaunchBox monitor.
- [ ] Launch an **eXoDOS** game that uses DOSBox 0.74, with eXo set to fullscreen:
  - [ ] it appears **only** on the game monitor, never on the main screen first;
  - [ ] it fills the monitor or is letterboxed on black;
  - [ ] the taskbar is covered.
- [ ] Launch an eXoDOS game that uses **DOSBox Staging** and one that uses **DOSBox-X**. Same checks.
- [ ] Launch an **eXoScummVM** game (ScummVM). Same checks.
- [ ] Launch an **eXoWin9x** game (DOSBox-X `x98`, started with `start` by `9xlaunch.bat`) and an
      **eXoWin3x** game. Same checks; the Win9x game must land on the game monitor even though
      LaunchBox reports it exited while Windows 98 is still booting.
- [ ] Launch a **non-eXo** platform: RetroArch or MAME if installed. Same checks.
- [ ] While a game runs: alt-tab to LaunchBox and back. The game stays on its monitor, and
      LaunchBox does not move.
- [ ] **Smoothness:** in Quest for Glory I (SCI, eXoDOS) go to character selection and move the mouse
      constantly for a minute. Music and game speed stay smooth. With **Measure DOSBox games while
      they run** on, `game-timing.log` shows single-digit "window messages over 5 ms" per 10 seconds
      and almost no dropouts (0.4.11: 300–460 and 50–60).
- [ ] Exit the game. The primary display, taskbar and desktop icons return to normal. LaunchBox is
      where it was, and other open windows are where they were.

## 5. Missing game monitor fallback

- [ ] Turn off or unplug the game monitor, then launch a game.
- [ ] A "Game monitor not found" notification appears. The game opens on the primary monitor, and
      no primary-display or resolution change happens.
- [ ] Reconnect the monitor and launch again. Games go to it, with no settings change needed.

## 6. Game launch while routing is paused

- [ ] Tray → **Pause Routing**. The menu now shows Resume Routing, and the tooltip says paused.
- [ ] Launch a game. It opens wherever the emulator puts it. Nothing is moved, and no display
      change happens.
- [ ] Resume Routing, then launch again. Routing works.

## 7. Emulator that opens a setup dialog or prompt first

- [ ] Launch an eXo game that has never been run, so eXo shows its install or language prompt in a
      console window.
- [ ] The console prompt is not moved or resized. Answer it.
- [ ] When the emulator window appears, it is placed on the game monitor.
- [ ] Launch an emulator that shows its own settings dialog first (for example 86Box). The dialog
      is not moved; only the main window is.

## 8. Game crash during play (mode and layout restore)

- [ ] In Settings → Monitors, enable **Switch the game monitor to** 640x480 (or another supported
      mode). Launch a game.
- [ ] In Task Manager, end the emulator process.
- [ ] Within a few seconds, the game monitor is back to its normal mode and the primary display is
      back to normal.
- [ ] Launch a game, then end **LaunchBoxMonitorPicker.exe** in Task Manager while the game runs.
      Start the app again: it restores the mode and layout at startup and logs "left over from a
      previous session".
- [ ] Reboot during a game with the mode switch active. After the reboot, the normal mode and
      layout are in place.

## 9. Automatic start with LaunchBox

- [ ] Exit the app from the tray. Open LaunchBox directly (not from the tray). The app appears in
      the tray within a few seconds, and LaunchBox moves to the frontend monitor.
- [ ] Repeat with Big Box.
- [ ] With the app running, open a second eXo collection's LaunchBox. It moves to the frontend
      monitor, and no second copy of the app starts.
- [ ] Open the LaunchBox of **every** eXo collection once, including ones on older LaunchBox versions
      (eXoWin3x ships LaunchBox 11.9 on .NET Core 3.1; eXoDREAMM and eXoScummVM ship 13.1x on .NET 6).
      For each, the app's log shows `Plugin event "FrontendStarted" from <that folder>`, and a game
      launched from it opens on the game monitor. (Up to 0.4.13 the plugin did not load in LaunchBox
      13.1x and older.)
- [ ] Exit the app while LaunchBox is open, then launch a game. The app starts, and the game still
      opens on the game monitor.
- [ ] Turn off "Start automatically when LaunchBox starts", exit the app, then open LaunchBox. The
      app does not start.

## 10. Updates

- [ ] Installed copy: tray → **Check for Updates...** finds the newer release and shows its notes.
      **Download and install** closes the app, installs silently and restarts it in the tray. About
      then shows the new version.
- [ ] With LaunchBox **open**, update the app, then launch a game without restarting LaunchBox.
      `%APPDATA%\LaunchBoxMonitorPicker\logs\plugin-loader.log` says "Plugin runtime updated from
      <old> to <new>", and the app's log shows the new plugin version for that launch.
- [ ] Updating from 0.4.x to 1.0.0: after each LaunchBox has been closed once with the app running,
      `Plugins\LaunchBoxMonitorPicker\LaunchBoxMonitorPicker.LaunchBoxPlugin.dll` in it is version
      1.1.0 (the .NET Core 3.1 loader; 0.4.x installed 1.0.0).
- [ ] Portable copy: the check shows a link to the release page instead of installing.
- [ ] Offline: the check reports that it could not check, and nothing breaks.
- [ ] When already up to date, the check says so.

## 11. Housekeeping

- [ ] Start with Windows on, then reboot. The app starts in the tray and does not start LaunchBox.
- [ ] Settings → LaunchBox → Remove plugin (with LaunchBox closed) removes the folder.
- [ ] Uninstall removes the app, its shortcuts and the start-with-Windows entry.
- [ ] Network monitor (for example Resource Monitor) while the app runs: no network connections.
