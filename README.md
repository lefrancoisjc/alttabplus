# AltTabPlus

A Windows Alt+Tab replacement for a specific problem: when several windows
are snapped together (Snap Layouts / Snap Groups), the native switcher shows
them both as a group *and* as individual windows. That clutters the picker
instead of simplifying it, and Windows has no official setting to fix it
([Microsoft Community thread](https://techcommunity.microsoft.com/discussions/windows11/snapped-window-groups-and-individual-windows/3842896)).

AltTabPlus replaces the switcher entirely: a snapped group becomes **one
tile**, with a badge for how many windows it contains.

The UI follows the Windows display language (English by default, French when
the OS UI is French).

Site: [lefrancoisjc.github.io/alttabplus](https://lefrancoisjc.github.io/alttabplus/)

## How it works

Windows exposes no public API for “which windows belong to the same Snap
Group” — that bookkeeping lives in the shell (`twinui.pcshell.dll`) with no
documented interface. The project infers groups from geometry:

1. **`Hooking/KeyboardHook.cs`** — a low-level keyboard hook
   (`WH_KEYBOARD_LL`) intercepts Alt+Tab so it never reaches the native
   switcher. Same approach as tools like AltTabTerminator or GoToWindow;
   there is no clean official way to disable the built-in picker.
2. **`Windows/WindowEnumerator.cs`** — enumerates Alt-Tab-eligible windows
   (visible, no owner, not tool windows, not cloaked).
3. **`Grouping/SnapGroupDetector.cs`** — groups windows by monitor, links
   rectangles that touch edge-to-edge, and keeps a group only if it covers
   enough of the monitor work area (the geometric signature of a Snap Layout
   rather than two windows that happen to sit next to each other).
4. **`UI/SwitcherOverlayForm.cs` + `UI/DwmThumbnail.cs`** — the overlay,
   with live thumbnails via `DwmRegisterThumbnail` (the same mechanism as
   taskbar previews). The DWM destination must be the top-level window: a
   child Panel is rejected with `E_INVALIDARG`.
5. **`Switching/SwitchTarget.cs`** — one tile is either a single window or
   a whole group; `Activate()` brings every window in the group forward.

## Switcher navigation

- **Down / Space** enters the selected group. Inside a group, Down keeps
  navigating the window grid; **Up** returns to the parent group and keeps
  it selected. At the root, arrow keys keep their grid navigation.
- **Escape** still clears the search first, then leaves a group, then
  closes the switcher.
- At the root, **left-click a group** expands it, as before. A click on a
  single-window tile, or on a window inside an expanded group, activates
  that window.
- **Hover** highlights a tile and, for group previews, its individual
  window. It does not activate anything or change the keyboard selection.
  Keyboard navigation clears the hover highlight. Enter / Alt release
  continues to activate the keyboard selection, not the hovered preview.
- Preview tooltips show the window title. When DWM previews are unavailable,
  fallback icons may look identical, but each cell and tooltip still refer
  to the corresponding window. Middle-click retains its previous scope:
  the entire group at the root, or one window in detail view.

### Multi-monitor mode

**One switcher per monitor** is optional and disabled by default. With
multiple monitors, it displays each monitor's windows on that monitor.
The overlay containing the most recently used eligible window or group,
other than the foreground target, is initially active and has a blue border.
If there is no other target, the foreground target stays selected. Tab and
the left/right arrows continue onto the next screen at the end of a list,
and reverse navigation crosses to the previous screen; empty screens are
skipped. **Only while this option is on**, Space cycles the active overlay
while preserving its selection; Down still expands a group. With the option
off, Space expands a group. Hovering does not change the active overlay or
keyboard selection; clicking a tile selects its overlay. An empty overlay
cannot be committed: Alt release or Enter leaves the switcher open.

Search filters all overlays. Escape clears the shared search first, then
leaves the active group or closes the switcher. Releasing Alt commits an
Alt+Tab selection; the alternate shortcut still uses Enter. An empty screen
shows an empty overlay and cannot activate a window.

**Current monitor** keeps the single-overlay behavior, including Space for
groups. **Other desktops** remains available: windows are distributed by
their reported monitors. If a window on another desktop has no identifiable
desktop or monitor, a notification explains that other desktops are excluded
for that switcher session; the saved preference is not changed. If a window's
monitor is unavailable, the switcher falls back to one overlay.

## Settings window

The settings window can be resized and maximized. Cards and input fields
follow its width; smaller heights use vertical scrolling. The minimum
client size is 480 x 360 at 96 DPI.

Its normal size and position are saved with the other settings after a
move/resize, when closing the window, and on application exit. Minimized
or maximized dimensions do not overwrite the normal bounds. At the next
launch, saved bounds are fitted to an available monitor's work area, so
disconnecting a monitor does not leave the window offscreen.

AltTabPlus does not list its own windows in the switcher by default.
**Show settings in the switcher** is optional and off by default. When it
is on, the open settings window can appear in AltTabPlus. Hidden helper
windows and the switcher overlay stay excluded.

The **Taskbar button** option keeps its previous meaning: when it is on,
closing settings minimizes the window and the taskbar button stays; when
it is off, closing hides the window. AltTabPlus stays in the notification
area and its icon reopens settings.

## Build

The project targets `net8.0-windows` (WinForms). `dotnet build` must run
**on Windows** — WinForms and the user32/dwmapi P/Invokes only work there:

```
dotnet build AltTabPlus.sln
```

or open `AltTabPlus.sln` in Visual Studio / Rider.

### Regression checks

On Windows, with the .NET 8 SDK, run the dependency-free checks:

```
dotnet run --project tests\AltTabPlus.Tests\AltTabPlus.Tests.csproj --configuration Release
```

They check bounds serialization/restoration (including a minimized
startup), offscreen recovery, resizing/layout, and real Win32 enumeration
of standard, hidden, and tool windows in the same process. Temporary
native test windows do not take focus; when two monitors are available,
two 2-pixel windows verify their real monitor assignments. The checks
write only a temporary settings file and leave the real settings.json
unchanged.

Switcher checks also exercise Down/Up/Escape navigation, parent selection
after refresh, left-click expansion of two-, three-, and five-window
groups, middle-click behavior, and hover/keyboard independence. Multi-monitor
checks cover distribution, independent selections, shared filtering, monitor
cycling, empty-monitor commit refusal, and configuration changes. These
checks use hidden fixture windows and intercept activation requests instead
of activating real applications.

Before packaging, also verify manually:

- Resize settings to the minimum and to a large size; check scrolling,
  all controls, and text at 100%, 150%, and 200% display scaling.
- Move settings to another monitor, quit from the tray, and restart.
  Repeat after maximizing/minimizing and after disconnecting that monitor.
- With **Taskbar button** on, closing settings minimizes the window and
  the button stays. With the option off, closing hides the window.
- Leave **Show settings in the switcher** off and confirm AltTabPlus does
  not list its own settings window. Turn the option on and confirm the
  open settings window can be selected.
- Move settings to another virtual desktop and toggle **Show other
  desktops**. Check inclusion/activation and confirm that hidden helpers
  and the overlay never appear, including while refreshing the switcher.
- Check that existing Snap Groups still expand with Space, click, or Down
  and activate normally while **One switcher per monitor** is off.
- In a group, select a different member and press Up: the root must return
  with that group still selected and without closing. Repeat after typing
  a filter with no matches; verify Escape still clears the filter first.
- At the root, click a group. It must expand rather than activate. Then
  click one window inside the group and confirm only that window activates.
- Hover previews, then use Tab/arrows/Enter or release Alt without moving
  the pointer. The keyboard selection must win; hovering alone must never
  activate a window. Verify tooltips with fallback icons and check that
  preview borders remain visible with live DWM thumbnails.
- Enable multi-monitor mode with two or more screens, including an empty
  screen. Check the blue active border, per-screen thumbnails, Space
  changing monitor, Down expanding a group, search, Escape, mouse clicks,
  Alt+Tab and the alternate shortcut. On an empty screen, Alt release must
  leave the switcher open.
  Repeat with **Current monitor**, **Other desktops**, minimized windows,
  display scaling, and after changing the monitor configuration. Disable
  multi-monitor mode and confirm the original behavior.

### Release

From the repo root, on Windows, with the .NET 8 SDK:

```
powershell -ExecutionPolicy Bypass -File scripts\build-release.ps1
powershell -ExecutionPolicy Bypass -File scripts\publish-release.ps1
```

`publish-release.ps1` writes a self-contained 64-bit exe (runtime included)
to `dist\`:

```
dist\AltTabPlus-1.0.0-win-x64.exe
dist\AltTabPlus-1.0.0-win-x64\AltTabPlus.exe
dist\AltTabPlus-1.0.0-win-x64.zip
dist\AltTabPlus-1.0.0-win-x64.sha256
```

Then pack the installer (Windows SDK — `makeappx` + a signing cert):

```
powershell -ExecutionPolicy Bypass -File scripts\publish-msix.ps1
```

```
dist\AltTabPlus-1.0.0-win-x64.msix
dist\AltTabPlus-1.0.0-win-x64.cer
dist\AltTabPlus-1.0.0-win-x64-msix.zip
```

The MSIX zip has `Install.ps1`: run it as administrator. It imports the
publisher certificate and sideloads the package. Settings stay in
`%LOCALAPPDATA%\AltTabPlus\settings.json` (the package does not virtualize
AppData).

Options: `-Version 1.0.1`, `-Mode framework-dependent` (smaller, needs the
.NET 8 Desktop x64 runtime), `-SkipZip`.

For a stable package identity across releases, create a cert once
(`scripts\new-msix-cert.ps1`) and add GitHub Actions secrets
`MSIX_PFX_BASE64` and `MSIX_PFX_PASSWORD`. Without them, CI signs with a
fresh self-signed cert (fine to install, not a clean in-place update).

The GitHub Actions workflow (`.github/workflows/ci.yml`) runs those scripts
on `windows-latest` for every push and PR. Zips and the MSIX show up under
**Actions**. A `v1.2.3` tag also publishes a GitHub Release.

For debug, run Visual Studio (or `dotnet run`) **as administrator** if you
need Alt+Tab inside elevated windows (classic UIPI: a non-admin keyboard
hook does not see keys destined for an admin window).

## Windows blocked the download

Prefer the **MSIX** from the latest GitHub Release (`*-msix.zip`). Open
the zip and run `Install.ps1` as administrator. That imports the publisher
certificate and installs the package.

The portable `.exe` zip is still unsigned. Windows then shows SmartScreen
or Smart App Control (“the developer could not be verified”):

1. Right-click `AltTabPlus.exe` → **Properties** → tick **Unblock** → OK.
   Or in PowerShell: `Unblock-File .\AltTabPlus.exe`
2. If SmartScreen still appears: **More info** → **Run anyway**.
3. If Smart App Control is on (Windows 11):
   Settings → Privacy & security → Windows Security → App & browser control
   → Smart App Control → Off. Then launch again.

A local `dotnet run` from this repo is not marked as an internet download
and should start without that prompt.

## Known limitations (v0)

- **Heuristic detection, not guaranteed.** Two windows resized by hand so
  they touch can be treated as a group; a Snap Group resized afterwards can
  be missed. The coverage threshold (`MinWorkAreaCoverage` in
  `SnapGroupDetector.cs`) is adjustable.
- Settings live in `%LOCALAPPDATA%\AltTabPlus\settings.json` and the tray /
  settings window. The MSIX installer sideloads a signed package; the
  portable zip is still an unsigned exe.
- **No advanced multi-desktop management** beyond the current filters.
- No telemetry, no network access — everything stays local.

## Possible roadmap

- [x] Persisted settings (alternate hotkey, launch at startup, taskbar)
- [x] DWM thumbnails for each window in a group (mini-grid in the tile)
- [ ] Detection threshold and theme in settings
- [ ] Explicit Snap Layout API if it ever becomes public, with the
      heuristic as fallback
- [x] MSIX sideload installer (`scripts/publish-msix.ps1`)
- [ ] Unit tests for `SnapGroupDetector` with simulated window geometry
      (no Win32 dependency required)

## Debug

The app has no console and no error UI, so everything is traced to
`%LOCALAPPDATA%\AltTabPlus\log.txt` (created on first launch): hook install,
window/group counts each time the switcher opens, HRESULT from
`DwmRegisterThumbnail` / `DwmUpdateThumbnailProperties`, and each
activation attempt. If something fails, start there.

For virtual-desktop comparisons, look for `Program: request source=alt-tab`
and `source=custom-hotkey`. Both use the same enumeration and grouping path.
If **Replace Alt+Tab** is disabled, Alt+Tab is handled by Windows instead
and produces no AltTabPlus request log.

Desktop filtering uses the public
`IVirtualDesktopManager.IsWindowOnCurrentVirtualDesktop` API, not the
foreground window's desktop ID (which is not a reliable active-desktop ID
for windows shown on all desktops). Windows on the current desktop share
one grouping bucket, including pinned windows; other desktops retain their
own IDs. If the COM API fails, a logged DWM-cloak fallback is used without
guessing the active desktop from the foreground window.

Each request records the foreground handle/desktop and query options.
`WindowEnum` lines record candidate handles, process names, desktop IDs,
current-desktop membership, cloak flags, and inclusion decisions. These
traces stay local and do not include window titles.

Manual regression check on Windows 11:

1. Enable **Replace Alt+Tab**, configure Alt+A as the alternate hotkey,
   and disable **Show other desktops**. Keep the pointer on one monitor.
2. With three desktops, create Firefox + Teams on desktop 1 and
   Copilot + Explorer + OneNote as a second layout. Pin Firefox and all
   second-layout windows to all desktops; leave Teams on desktop 1 only.
3. Without switching desktops, focus each window in turn and compare
   Alt+Tab with Alt+A, closing the picker with Escape between requests.
   The eligible window set must stay the same. Tile order and inferred
   grouping may still depend on Z-order when snap cells overlap.
4. Verify Space expands detected groups, Escape returns, and activation
   still works (Alt release for Alt+Tab, Enter for Alt+A).
5. Repeat on desktops 2 and 3: pinned windows must remain available,
   Teams must be absent. Enable **Show other desktops** and check that
   Teams reappears as an other-desktop window without mixing desktops'
   grouping buckets. Also check minimized-window and monitor filters.

Two classic Win32 traps already handled in the code:

- **`GetWindowRect` lies slightly.** It includes an invisible resize-border
  that Windows 10/11 adds around most windows, so two snapped windows look
  like they overlap instead of touching. `WindowEnumerator` uses
  `DWMWA_EXTENDED_FRAME_BOUNDS` for the real visual rect.
- **`SetForegroundWindow` is ignored from a background process.** Windows
  blocks focus stealing; a direct call from our hook often does nothing.
  `ForegroundActivator` uses `AttachThreadInput`, the usual workaround for
  third-party Alt+Tab replacements.

## License

[PolyForm Noncommercial 1.0.0](https://polyformproject.org/licenses/noncommercial/1.0.0)
— see [`LICENSE`](./LICENSE).

Personal, non-profit, and research use is allowed.
Commercialization (sale, paid licensing, inclusion in a paid product, etc.)
is reserved to Jean-Charles Lefrançois. Commercial use requires written
permission from the copyright holder.
