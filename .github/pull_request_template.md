## What and why

<!-- What does this change, and why? Link the issue if there is one. -->

## How it was tested

- [ ] `dotnet build -c Release` (warnings as errors) passes
- [ ] `dotnet test -c Release` passes, with new or updated tests for any Core change
- [ ] Tested on real hardware (needed for window or display changes): monitors used, emulator(s), result

## Checklist

- [ ] No hardcoded monitor index, count, resolution, path or game
- [ ] Only the launched game's window is changed; any display change is journaled and restored
- [ ] `CHANGELOG.md` updated under **Unreleased**
