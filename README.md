<img src="docs/icon.png" alt="Win11 Docker icon" width="96" align="right">

# Win11 Docker

Turns the Windows 11 taskbar into a dock: one rounded pill that hugs the app icons and a separate
rounded pill around the system tray, with your choice of colour, transparency, blur and black and
white icons.

![The desktop with Win11 Docker running: a rounded pill around the app icons and another around the system tray](docs/desktop.jpg)

![The taskbar row: the apps pill on the left, the tray pill on the right, wallpaper showing between them](docs/taskbar.png)

| App icons | System tray |
|---|---|
| ![Close-up of the apps pill](docs/apps-pill.png) | ![Close-up of the tray pill](docs/tray-pill.png) |

- Pills follow the icons as apps open and close, on centred and left-aligned taskbars.
- With Windows' "Automatically hide the taskbar" on, each pill reveals on its own: touch the
  screen edge under the app icons and only the apps pill comes up; touch it under the tray and
  only the tray pill comes up. Win key and notifications bring up both.
- Optionally, the tray pill stays hidden until you point at its place; it slides up, and away
  again when you leave.
- Windows' notification pop-ups can appear in any corner of the screen (top left by default) or
  drop down from the top centre, with their own chime, and with rounded or square corners.
- The settings window comes in two themes, Dark and Cafe, with or without rounded corners, and
  the icon follows the theme.
- Exiting puts the taskbar, the notification corner, corners and sound back.

## Download

Get the latest version from [Releases](https://github.com/morganbanet/win11-docker/releases/latest).
Windows 11, x64.

- **Installer** (`...-setup.exe`): installs for your account only, with no admin prompt, into
  `%LocalAppData%\Programs\Win11 Docker`. It adds a Start menu shortcut, can start Win11 Docker
  when you sign in, and shows up in Installed apps. Installing over an older version quits that
  one first. Uninstalling quits Win11 Docker, puts the taskbar, notifications and sounds back,
  removes its start-up entry and deletes its files; your settings are kept.
- **Zip**: unzip it and run `Win11Docker.exe`. Nothing is installed.

## Taskbar colour, transparency and blur

The **Look** tab of the settings changes the taskbar's background inside the pills, with the
icons staying solid:

| Look | What it does |
|---|---|
| Windows | Windows' own background (nothing is changed) |
| Solid | Any colour, fully opaque |
| See-through | Any colour with an opacity slider; at 0 % the background disappears entirely |
| Blur | Frosted glass: your wallpaper, blurred, with a tint colour and strength |

![The taskbar with the Blur look: the wallpaper behind the pills is blurred and lightly tinted, the icons stay sharp](docs/taskbar-blur.png)

**About Blur:** Windows' own blur does not reach the taskbar from outside Explorer on current
Windows 11 builds, so Win11 Docker draws it: it blurs the part of your wallpaper that sits behind
the taskbar and shows that as the background. Maximised windows stop above the taskbar, so what is
behind it is the wallpaper almost all the time; a window dragged underneath the taskbar will not
show through blurred. The picture is redrawn when the wallpaper changes.

The thin line along the top edge of the taskbar can be hidden too, and **Black and white icons**
shows every icon on the taskbar and in the tray in greyscale, Start included. The icons stay live:
new apps, changed icons and the press animation all show in black and white too.

![The taskbar with black and white icons: every app icon and the Start button in greyscale over the wallpaper](docs/taskbar-mono.png)

Each look can be different depending on what is on screen. The first one that applies, in this
order, wins: **Task View** open (the Alt+Tab switcher counts too), **Search** open, **Start** open,
**a window is maximised**, **a window is open**, otherwise the **normal** look. For example:
see-through on an empty desktop, solid as soon as a window is open.

| See-through, line hidden | Solid black |
|---|---|
| ![The taskbar with a fully see-through background: the icons float over the wallpaper](docs/taskbar-clear.png) | ![The taskbar with a solid black background](docs/taskbar-solid.png) |

![The Look tab: the Black and white icons switch, then a tile per situation with Windows / Solid / See-through / Blur, under a live preview of the taskbar with greyscale icons](docs/settings-appearance.png)

**How:** Windows 11 draws the taskbar's background inside Explorer, so there is no way to change
it from outside. When you pick a look other than Windows, or black and white icons, Win11 Docker
loads a small component (`native/Win11DockerTAP`, C++) into Explorer through Windows' XAML
diagnostics interface. It changes only the taskbar's background rectangle and top line, and for
black and white icons lays a live greyscale copy of each icon over it (a composition effect);
Explorer's originals are kept: exiting Win11 Docker (or `--restore`, or the crash watchdog) puts
them back, and restarting Explorer unloads the component. While every look is left at Windows and
the icons in colour, nothing is loaded into Explorer.

## Notifications

The **Notifications** tab picks the corner of the screen where Windows' notification pop-ups
appear: top left (the default), top centre, top right, bottom left, or bottom right, which is where
Windows puts them and leaves them alone. They keep the same gap from the side of the screen that
Windows gives them. Along the top they sit as close to the top edge as to the side (Windows' pop-up
leaves extra room above its first card, which Win11 Docker takes up).

In the left corners notifications slide in from the left edge of the screen and leave through it
again, the way they come and go through the right edge in Windows' own corner. At the top centre
they slide down from the top edge and back up through it, like a toast.

**Play the Win11 Docker chime** (on by default) plays a short chime of its own whenever a
notification pops up, instead of Windows' sound. With Do Not Disturb on, notifications go straight
to the notification centre and nothing plays.

**Rounded corners** (on by default) keeps Windows' rounded pop-ups; switch it off for square
corners.

**How:** Windows shows notifications in one pop-up window of its own, which it uncloaks for each
notification in the bottom-right corner. Win11 Docker watches for that window and moves it. For
the left corners (and the top centre) it keeps the window hidden and just off the screen's left
(or top) edge while Windows' own slide (from the right, inside the window) plays, then slides the
window in from the edge. Windows gives no sign when a notification starts to leave, so Win11 Docker
watches the cards inside the pop-up through UI Automation; when one starts sliding right, it cuts
the card out of the window and slides a picture of it out through the left (or top) edge instead.

Square corners use the same component as the taskbar look, loaded into ShellExperienceHost (the
Windows process that shows notifications) only once the option is on. It sets the corner radius of
the pop-up's cards to zero and keeps the originals, which go back when the option is turned off,
Win11 Docker exits, or `--restore` or the crash watchdog runs. ShellExperienceHost is a sandboxed
process, so Win11 Docker lets sandboxed apps read (not change) the folder the component sits in,
`%LocalAppData%\Win11Docker\tap`. The Notification Centre is left as it is.

The chime is played by Win11 Docker itself: Windows plays notification sounds from a sandboxed
process that can only read sounds in Windows' own folders. So while the option is on, the
notification sounds of your sound scheme (Default, Instant Message, Mail, SMS and Reminder) are
set to none. The sounds you had are kept and put back when the option is turned off or Win11
Docker exits (or `--restore`, or the crash watchdog). Alarms and calls keep their sounds.

The chime is "New Notification 010" by Universfield, from Pixabay, under the Pixabay Content
License.

## Build and run

Needs the .NET 10 SDK and the Visual Studio C++ build tools (x64, with the Windows SDK), for the
Explorer component. The build finds them with `vswhere`.

```powershell
dotnet publish src/Win11Docker/Win11Docker.csproj -c Release -o publish
```

```powershell
.\publish\Win11Docker.exe
```

A tray icon appears (Windows 11 may put it under the **^** of hidden icons at first: drag it onto
the taskbar to keep it in view). Right-click it for **Enabled**, **Settings...**, **Start with
Windows** and **Exit**; double-click opens the settings. Starting Win11 Docker again while it runs
also opens the settings.

![The settings window: a live preview of the taskbar on your wallpaper, pill-shaped Shape / Look / Behaviour / About tabs, and tiles with sliders for corner radius, padding, margins and screen-edge margin](docs/settings.png)

Every change applies to the taskbar immediately, and the preview at the top of the settings
follows along. The **Behaviour** tab has the on/off switch, Start with Windows, hiding the tray pill
until hovered, revealing pills one at a time when the taskbar auto-hides, and spreading the pills
into a full bar while a window is maximised.

The **Theme** tab changes how the settings window itself looks (the taskbar keeps its own look):
**Dark**, deep ink with the icon's blue and mint, or **Cafe**, latte and cream with caramel
accents. The tray icon and the window's icon switch with it. **Rounded corners** rounds the
window, its tiles, tabs, buttons and switches; off makes them all square. The window's own
corners are drawn by Windows, so they are rounded wherever Windows rounds windows. It is an
ordinary window, so it drags, snaps and maximises like any other.

![The Behaviour tab: switches for Win11 Docker on, Start with Windows, hide the tray until hovered, reveal pills one at a time, and full bar when maximised](docs/settings-behaviour.png)

| Command | What it does |
|---|---|
| `Win11Docker.exe` | Run (one instance) |
| `Win11Docker.exe --restore` | Stop a running instance, un-clip every taskbar and put the notification corners and sounds back |
| `Win11Docker.exe --probe --log file.txt` | Read-only report of what Win11 Docker measures on the taskbar |
| `Win11Docker.exe --trace 30 --log file.txt` | Read-only log of taskbar changes for 30 s |
| `Win11Docker.exe --spike-region 30 --log file.txt` | Clip the taskbar for 30 s, log whether it holds, restore |

Settings live in `%AppData%\Win11Docker\settings.json`, the log of the last run in
`%LocalAppData%\Win11Docker\dock.log`.

The installer needs [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`winget install
JRSoftware.InnoSetup`). This publishes a self-contained exe and builds
`installer\Output\Win11Docker-v<version>-win-x64-setup.exe`:

```powershell
powershell -ExecutionPolicy Bypass -File installer\build-installer.ps1
```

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
- `Taskbar/WallpaperBlur.cs` makes the Blur look's picture from the wallpaper behind the taskbar;
  `Taskbar/TrayPeek.cs` decides when a hidden tray pill shows.
- `UI/SettingsWindow.xaml` is the settings window (WPF); `UI/IconArt.cs` draws the icon.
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
