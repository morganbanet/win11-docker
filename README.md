# Win11 Docker

Turns the Windows 11 taskbar into a dock: one rounded pill that hugs the app icons and a separate
rounded pill around the system tray.

![The desktop with Win11 Docker running: a rounded pill around the app icons and another around the system tray](docs/desktop.jpg)

![The taskbar row: the apps pill on the left, the tray pill on the right, wallpaper showing between them](docs/taskbar.png)

| App icons | System tray |
|---|---|
| ![Close-up of the apps pill](docs/apps-pill.png) | ![Close-up of the tray pill](docs/tray-pill.png) |

- Pills follow the icons as apps open and close, on centred and left-aligned taskbars.
- With Windows' "Automatically hide the taskbar" on, each pill reveals on its own: touch the
  screen edge under the app icons and only the apps pill comes up; touch it under the tray and
  only the tray pill comes up. Win key and notifications bring up both.
- No system setting is changed, and exiting puts the taskbar back.

## Taskbar colour and transparency

The **Appearance** tab of the settings changes the taskbar's background inside the pills, with
the icons staying solid:

| Look | What it does |
|---|---|
| Windows default | Windows' own background (nothing is changed) |
| Solid colour | Any colour, fully opaque |
| See-through colour | Any colour with an opacity slider; at 0 % the background disappears entirely |

The thin line along the top edge of the taskbar can be hidden too.

Each look can be different depending on what is on screen. The first one that applies, in this
order, wins: **Task View** open (the Alt+Tab switcher counts too), **Search** open, **Start** open,
**a window is maximised**, **a window is open**, otherwise the **normal** look. For example:
see-through on an empty desktop, solid as soon as a window is open.

| See-through, line hidden | Solid black |
|---|---|
| ![The taskbar with a fully see-through background: the icons float over the wallpaper](docs/taskbar-clear.png) | ![The taskbar with a solid black background](docs/taskbar-solid.png) |

![The Appearance tab: a "When" list of situations, the background type, colour, opacity and a checkbox for the top line](docs/settings-appearance.png)

**How:** Windows 11 draws the taskbar's background inside Explorer, so there is no way to change
it from outside. When you pick a look other than Windows default, Win11 Docker loads a small
component (`native/Win11DockerTAP`, C++) into Explorer through Windows' XAML diagnostics
interface. It changes only the taskbar's background rectangle and top line, and keeps Explorer's
originals: exiting Win11 Docker (or `--restore`, or the crash watchdog) puts them back, and
restarting Explorer unloads the component. While every look is left at Windows default, nothing is
loaded into Explorer.

There is no blurred (acrylic) look: the acrylic brush does not blur inside the taskbar on current
Windows 11 builds, and a hand-made blur is not implemented.

## Build and run

Needs the .NET 10 SDK and the Visual Studio C++ build tools (x64, with the Windows SDK), for the
Explorer component. The build finds them with `vswhere`.

```powershell
dotnet publish src/Win11Docker/Win11Docker.csproj -c Release -o publish
```

```powershell
.\publish\Win11Docker.exe
```

A tray icon appears. Right-click it for **Enabled**, **Settings...**, **Start with Windows** and
**Exit**; double-click opens the settings. Starting Win11 Docker again while it runs also opens
the settings.

![The Shape tab of the settings: sliders for corner radius, top and bottom margin, padding around icons and margin at screen edges, plus options for a separate tray pill, revealing each pill on its own when auto-hidden, and filling the taskbar while a window is maximised](docs/settings.png)

Every change applies to the taskbar immediately.

| Command | What it does |
|---|---|
| `Win11Docker.exe` | Run (one instance) |
| `Win11Docker.exe --restore` | Stop a running instance and un-clip every taskbar |
| `Win11Docker.exe --probe --log file.txt` | Read-only report of what Win11 Docker measures on the taskbar |
| `Win11Docker.exe --trace 30 --log file.txt` | Read-only log of taskbar changes for 30 s |
| `Win11Docker.exe --spike-region 30 --log file.txt` | Clip the taskbar for 30 s, log whether it holds, restore |

Settings live in `%AppData%\Win11Docker\settings.json`, the log of the last run in
`%LocalAppData%\Win11Docker\dock.log`.

## If something goes wrong

- Run `Win11Docker.exe --restore`, or restart Windows Explorer from Task Manager. Either one
  brings the full taskbar, and Windows' own background, back.
- If Win11 Docker is killed, a small watchdog (a second `Win11Docker.exe` process) un-clips the
  taskbar.
- If Win11 Docker cannot measure the taskbar (for example after a Windows update renames things),
  it leaves the taskbar untouched and says so in the log. `--probe` shows what it sees.

## How it works

- `Taskbar/TaskbarLayoutReader.cs` measures the icon strip and the tray through UI Automation on
  the XAML taskbar (`TaskbarFrame` > `TaskbarFrameRepeater`, and the `SystemTray.*` buttons).
- `Taskbar/RegionBuilder.cs` turns those measurements and the settings into pill rectangles.
- `Taskbar/PillAnimator.cs` moves every pill edge smoothly: outwards at once (a new icon, a
  maximised window), inwards only once the taskbar has settled, so icons it is still sliding
  are not cut off.
- `Taskbar/AlignmentWatcher.cs` notices the icon alignment setting changing, so the pill can
  widen to cover the icons' whole flight from one side to the other before they move.
- `Taskbar/AutoHideController.cs` decides which pills exist while the taskbar is auto-hidden,
  sliding or shown.
- `Taskbar/SwapOverlay.cs` plays the slide when you move from one pill's edge to the other while
  the taskbar is already up (Windows plays none then): a picture of the old pill slides down and
  a live thumbnail of the new one slides up, on short-lived overlay windows.
- `Taskbar/TaskbarShaper.cs` applies the pills with `SetWindowRgn` and re-applies if explorer
  resets the region.
- `Taskbar/AppearanceClient.cs` loads the Explorer component when needed and sends it the look;
  `Taskbar/ScreenWatcher.cs` and `AppearanceState.cs` work out which look applies.
- `native/Win11DockerTAP/tap.cpp` is the Explorer component: it finds the taskbar's
  `BackgroundFill` and `BackgroundStroke` rectangles and swaps their brush and visibility.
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
- Some antivirus tools are wary of programs that load code into Explorer, which the Appearance
  feature does.
- Per-pill auto-hide rides on Windows' own auto-hide, which (on the build this was written on)
  is only available with the taskbar at the bottom. With the taskbar at the top the pills are
  always visible. The reveal logic already handles a top taskbar, but that path has only been
  unit-tested because Windows will not hide a top taskbar.

## Tests

```powershell
dotnet test
```
