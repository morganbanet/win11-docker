# Win11 Docker

Turns the Windows 11 taskbar into a dock: one rounded pill that hugs the app icons and a separate
rounded pill around the system tray.

> Built with Claude Fable 5.2.

- Pills follow the icons as apps open and close, on centred and left-aligned taskbars.
- With Windows' "Automatically hide the taskbar" on, each pill reveals on its own: touch the
  screen edge under the app icons and only the apps pill comes up; touch it under the tray and
  only the tray pill comes up. Win key and notifications bring up both.
- Nothing is injected into explorer.exe and no system setting is changed. Exiting puts the
  taskbar back.

## Build and run

Needs the .NET 10 SDK (Windows).

```powershell
dotnet publish src/DockTB/DockTB.csproj -c Release -o publish
```

```powershell
.\publish\DockTB.exe
```

A tray icon appears. Right-click it for **Enabled**, **Settings...**, **Start with Windows** and
**Exit**; double-click opens the settings. Starting DockTB again while it runs also opens the
settings.

| Command | What it does |
|---|---|
| `DockTB.exe` | Run (one instance) |
| `DockTB.exe --restore` | Stop a running instance and un-clip every taskbar |
| `DockTB.exe --probe --log file.txt` | Read-only report of what DockTB measures on the taskbar |
| `DockTB.exe --trace 30 --log file.txt` | Read-only log of taskbar changes for 30 s |
| `DockTB.exe --spike-region 30 --log file.txt` | Clip the taskbar for 30 s, log whether it holds, restore |

Settings live in `%AppData%\DockTB\settings.json`, the log of the last run in
`%LocalAppData%\DockTB\dock.log`.

## If something goes wrong

- Run `DockTB.exe --restore`, or restart Windows Explorer from Task Manager. Either one brings
  the full taskbar back.
- If DockTB is killed, a small watchdog (a second `DockTB.exe` process) un-clips the taskbar.
- If DockTB cannot measure the taskbar (for example after a Windows update renames things), it
  leaves the taskbar untouched and says so in the log. `--probe` shows what it sees.

## How it works

- `Taskbar/TaskbarLayoutReader.cs` measures the icon strip and the tray through UI Automation on
  the XAML taskbar (`TaskbarFrame` > `TaskbarFrameRepeater`, and the `SystemTray.*` buttons).
- `Taskbar/RegionBuilder.cs` turns those measurements and the settings into pill rectangles.
- `Taskbar/TransitionPolicy.cs` grows the pill immediately and shrinks it only once the layout
  has settled, so icons are never clipped during the taskbar's own animation.
- `Taskbar/AutoHideController.cs` decides which pills exist while the taskbar is auto-hidden,
  sliding or shown.
- `Taskbar/SwapOverlay.cs` plays the slide when you move from one pill's edge to the other while
  the taskbar is already up (Windows plays none then): a picture of the old pill slides down and
  a live thumbnail of the new one slides up, on short-lived overlay windows.
- `Taskbar/TaskbarShaper.cs` applies the pills with `SetWindowRgn` and re-applies if explorer
  resets the region.
- `Taskbar/Engine.cs` is the single background thread that drives all of it; `ShellEvents.cs`
  feeds it system events (explorer restart, windows opening, display changes).

## Limits

- The taskbar is clipped, not moved: the gaps are see-through and clicks there reach whatever is
  underneath.
- Corners are not anti-aliased (window regions are 1-bit).
- With a bottom margin above 0, the bottom-most pixel rows of the screen are not part of the
  pills, so "throwing" the mouse to the screen edge does not land on an icon. Set the bottom
  margin to 0 if you want that back.
- Depends on internal taskbar element names; a Windows update can change them.
- Per-pill auto-hide rides on Windows' own auto-hide, which (on the build this was written on)
  is only available with the taskbar at the bottom. With the taskbar at the top the pills are
  always visible. The reveal logic already handles a top taskbar, but that path has only been
  unit-tested because Windows will not hide a top taskbar.

## Tests

```powershell
dotnet test
```
