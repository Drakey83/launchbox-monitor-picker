# Launch harness

A developer tool (not shipped) that checks, on real hardware, that games open fullscreen on the game
monitor. It does what LaunchBox and the plugin do, against the Monitor Picker app that is running:

1. sends `BeforeLaunch` over the app's pipe and applies the environment variables the app replies with;
2. starts the game's file the way LaunchBox does (a `.bat` through the shell, in its own folder);
3. sends `AfterLaunch`, and `Exited` as soon as the started process ends (eXo's `start` hand-offs
   included), exactly like LaunchBox;
4. records every window of the processes the launch started (size, monitor, frame, topmost), and
   takes a screenshot of the game monitor at the end;
5. closes everything the launch started and moves on to the next case.

Each case gets a verdict: **PASS** when the game's window is borderless and covers the game monitor
(or is centred on the app's black backdrop), **FAIL** when it is windowed, on another monitor, was
ever shown on another monitor, or never appeared. The game monitor is whatever the app routes to, so
the harness works for any setup. Look at the screenshots too: a verdict cannot see menus drawn inside
a window or a dialog waiting for input.

## Running it

Games and emulators open on the game monitor with sound for the length of each case, and may take
keyboard focus, so run it when the PC is free.

```powershell
dotnet build tools/LaunchHarness
tools/LaunchHarness/bin/Debug/net10.0-windows/LaunchHarness.exe cases.json results.txt
tools/LaunchHarness/bin/Debug/net10.0-windows/LaunchHarness.exe cases.json results.txt "DREAMM|86Box"
```

The optional third argument runs only cases whose name contains one of the `|`-separated words.
To test a change, run the app from your build output (close the installed one first).

## Case file

```json
{
  "launchBoxDirectory": "E:\\eXoDOS\\eXoDOS",
  "cases": [
    { "name": "DOSBox 0.74 - 4D Prince of Persia", "platform": "MS-DOS",
      "file": "E:\\eXoDOS\\eXoDOS\\eXo\\eXoDOS\\!dos\\4DPrince\\4D Prince of Persia (1994).bat", "seconds": 30 },
    { "name": "DOSBox Staging 0.81 (no game)", "platform": "MS-DOS",
      "file": "E:\\eXoDOS\\eXoDOS\\eXo\\emulators\\dosbox\\staging0.81.0a\\dosbox.exe",
      "arguments": "-conf \".\\emulators\\dosbox\\options.conf\" -nomenu -noconsole",
      "workingDirectory": "E:\\eXoDOS\\eXoDOS\\eXo", "seconds": 20 }
  ]
}
```

For an emulator build with no installed game, start the emulator the way the collection's launch
script does (same arguments and configuration files) without a game; window and fullscreen handling
does not depend on the game. Point configuration arguments at copies when the emulator would
otherwise save its settings into the collection.

## Coverage on eXo (December 2026)

Every emulator build the eXo collections use opens fullscreen on the game monitor (checked with
screenshots): every DOSBox build eXo ships (0.63, 0.73, 0.74, Daum, DWD, ECE 4230/4460/4481/svn,
GunStick, MPU, TC, Staging 0.80.1 and 0.81.0a, DOSBox-X `x`, `x2` and `x98`), Windows 3.x games
(DOSBox ECE), Windows 9x games (DOSBox-X, 86Box and PCBox), ScummVM (2.5, 2.7, 2.8 and svn builds)
and DREAMM (2.1.2, 3.01). DREAMM 2.1.1 in that install exits on its own with an empty config and no
eXo game uses it.

Some eXo launch scripts ask questions in their console first (DREAMM's version and language menus,
Broken Sword's platform menu). The harness cannot answer them, so for those games the case runs the
emulator with exactly the command the script runs after the choice. When playing, the console
appears on the game monitor and the player answers it there.
