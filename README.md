# OledSplitTaskbar

Per-monitor taskbar auto-hide for Windows 10 and 11.

**Its main purpose is to hide the taskbar only on the monitors you choose, instead of
using Windows' system-wide "Automatically hide the taskbar" setting.** Windows can only auto-hide
the taskbar on every monitor at once. OledSplitTaskbar hides it on the monitors you pick (e.g. an
OLED, to avoid burn-in) while every other monitor keeps a normal, always-visible taskbar that
maximized windows never slide under. It replaces the Windows setting rather than adding to it:
the setting is turned off while the app runs and restored when it exits.

> **Status: beta (v0.5.0-beta).** Works day-to-day on the author's Windows 11 setup, but
> it hasn't been tested widely (Windows 10, other GPUs, other taskbar layouts). It changes
> system-wide taskbar and desktop settings while it runs; see
> [What it changes on your system](#what-it-changes-on-your-system) before using it.
>
> **Use at your own risk.** The software is provided "as is", without warranty, and the author
> accepts no liability for its use. Read the [DISCLAIMER](DISCLAIMER.md) before using it.

## Install

1. Install the [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)
   if you don't have it.
2. Download `OledSplitTaskbar-<version>-win-x64.zip` from the repository's **Releases** page, check
   its SHA-256 against the release notes, and extract it anywhere.
3. Run `OledSplitTaskbar.exe`. The binary isn't code-signed, so SmartScreen may warn you the first time.
   On first launch you're asked to accept the disclaimer; nothing on your system is changed until you do.

**Upgrading from `OledTaskbarFix`** (the pre-0.5 name): exit the old version first. Your settings
in `%AppData%\OledTaskbarFix` and a "Start with Windows" entry are migrated automatically on first launch.

## How it works

Windows' own "Automatically hide the taskbar" is **global**: it hides every taskbar, and it
gives every monitor a full-screen work area (which is why maximized windows end up under
the taskbar on monitors where it's visible). So the app does it differently:

1. **Global auto-hide is turned OFF** while the app runs, so Explorer reserves taskbar space
   on every monitor again. The original setting is put back on exit (see `RestoreAutoHideOnExit`).
2. **Detection.** Monitors are listed with `EnumDisplayMonitors`. Each one gets a stable ID (the
   monitor's device-interface path) and friendly name from `QueryDisplayConfig`. Taskbars are found as
   `Shell_TrayWnd` plus every `Shell_SecondaryTrayWnd` (including hidden ones) and matched to monitors
   with `MonitorFromWindow`.
3. **Selected monitors.** The taskbar is made **fully transparent and click-through** (layered
   window, alpha 0). It is not hidden with `ShowWindow`; see "Why transparency" below. The monitor's
   work area is set to the full monitor rect with `SPI_SETWORKAREA` **without** `SPIF_SENDCHANGE`,
   and the app then resizes that monitor's maximized windows itself, keeping each window's frame
   overhang. See "Why no broadcast" below.
4. **Reveal on demand.** The cursor is polled every 40 ms. The taskbar becomes opaque again as a
   topmost **overlay** when either:
   - the cursor reaches the monitor's taskbar edge (2 px), or
   - Start, search or another shell surface becomes the foreground window on that monitor (e.g. the Win key).

   The work area stays expanded, so maximized windows don't jump.
   It hides again 400 ms after the cursor leaves the taskbar. It never hides while the Start menu,
   search, a jump list, a thumbnail preview, the tray overflow or a flyout is open, or while the
   taskbar has keyboard focus.
5. **Robustness.**
   - A hidden top-level window listens for `WM_DISPLAYCHANGE`, `WM_DPICHANGED`, `WM_SETTINGCHANGE`
     (work area, `TraySettings`), resume from sleep, session unlock, logoff/shutdown, and the
     `TaskbarCreated` message (Explorer restart).
   - Every 2 s a topology fingerprint (taskbar windows and monitor rects) is compared, to catch anything missed.
   - Every tick, the hidden state and the expanded work area are verified. If something made the
     taskbar opaque or reset the work area, the app re-applies, rate-limited with back-off.
6. **Clean exit.**
   - Before changing anything, the app writes `%AppData%\OledSplitTaskbar\recovery.json` with the
     original auto-hide state, each monitor's taskbar-visible work area, and the original window style
     of each taskbar it makes transparent.
   - It restores from that on Exit, unhandled exceptions, process exit, logoff/shutdown and console Ctrl+C.
   - If it's killed hard (Task Manager), the file is still there and the **next launch** restores first.

### Why no broadcast

The obvious call, `SPI_SETWORKAREA` with `SPIF_SENDCHANGE`, broadcasts `WM_SETTINGCHANGE`.
Measured on Windows 11 (build 26300), Explorer reacts to that broadcast within ~200 ms. It recomputes its
taskbar reservation, which **resets the work area and re-shows hidden taskbars**, and broadcasts
again. Re-applying then loops forever, and maximized windows resize over and over.

Without the broadcast, Explorer leaves the expanded work area alone, both while the taskbar is
hidden and while it's revealed as an overlay. The cost is that maximized windows aren't notified,
so `WorkArea.cs` moves them itself (`SetWindowPos`, async, window stays maximized). Windows that
maximize later pick up the new work area automatically.

### Why transparency instead of `SW_HIDE`

Measured on the same machine: every `ShowWindow` show/hide of the **primary** taskbar (`Shell_TrayWnd`)
makes Explorer itself recompute and broadcast the work area: once on show and twice on hide. So every
reveal shrank maximized windows for ~50–100 ms until the app re-expanded them. That was the visible
flicker. Secondary taskbars don't do this.

Changing only the layered alpha sends Explorer no show/hide notification. Over repeated reveal/hide
cycles that measured **zero** broadcasts and zero work-area changes. An alpha-0 layered window is also
click-through: a screen capture of the strip showed the window underneath, and `WindowFromPoint`
returned that window too. As far as Explorer knows the taskbar never stops being visible, so it also
never "re-shows" it.

(DWM cloaking would be cleaner, but `DWMWA_CLOAK` on another process's window returns `E_ACCESSDENIED`.)

Non-selected monitors are left to Explorer. The one exception: if one is found with a full-screen work
area while its taskbar is visible (left over from global auto-hide or a crash), its proper work area is restored.

## Usage

Run `OledSplitTaskbar.exe`; it lives in the system tray. Click the icon:

- **Monitor list.** Shows friendly name, resolution and primary. Checked = taskbar auto-hides on that monitor.
  Selections are stored by stable ID, so reconnecting or rearranging monitors keeps them.
  Selected monitors that aren't connected are shown as "(disconnected)"; click one to forget it.
- **Start with Windows.** Uses `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.
- **Open log folder.** Opens `log.txt`, which records detection results, each reveal and hide (with the
  reason), every time something reset the work area or the taskbar's transparency, and every restore. Look here first when something misbehaves.
- **Exit.** Restores everything.

Settings are in `%AppData%\OledSplitTaskbar\settings.json`:

| Setting | Default | Meaning |
|---|---|---|
| `SelectedMonitorIds` | `[]` | Device paths of auto-hide monitors |
| `TriggerZonePixels` | `2` | Edge strip that reveals the taskbar |
| `HideDelayMs` | `400` | Delay before hiding after the cursor leaves |
| `PollIntervalMs` | `40` | Cursor poll interval |
| `FullscreenGuardPixels` | `1` | Pixels left uncovered at the taskbar edge of an auto-hide monitor (tray: "Cursor-freeze guard"). `0` lets maximized windows cover the whole monitor; see Known limitations. |
| `RestoreAutoHideOnExit` | `true` | Put the original global auto-hide setting back on exit. Set `false` to keep it off. |

A v1 settings file (monitors saved by screen rect) is converted automatically on first launch.

## What it changes on your system

While running, the app changes these system-wide settings. It puts all of them back when it exits:

| What | While running | On exit |
|---|---|---|
| Global "Automatically hide the taskbar" | Forced **off** | Restored to your original value (unless `RestoreAutoHideOnExit` is `false`) |
| Taskbar windows on selected monitors | Made layered + transparent (`WS_EX_LAYERED`, alpha 0) | Original window style restored |
| Work area of selected monitors | Expanded to (almost) the full monitor | Taskbar-visible work area restored |
| Maximized windows on selected monitors | Resized to the new work area | Resized back |
| `HKCU\…\CurrentVersion\Run\OledSplitTaskbar` | Only if you enable "Start with Windows" | Left as you set it |

No administrator rights are needed; nothing is installed and no system files are modified.

### If something is left behind

If the app is killed without a chance to clean up (Task Manager, crash, power loss), a taskbar can
stay transparent and global auto-hide can stay off. The app keeps `recovery.json` for this:

1. **Start the app again.** It restores everything from `recovery.json` before doing anything else.
   Then choose **Exit** if you don't want it running.
2. If that's not possible, **restart Windows Explorer** (Task Manager → Windows Explorer → Restart).
   That recreates the taskbars from scratch. Then re-check *Settings → Personalization → Taskbar →
   Taskbar behaviors → Automatically hide the taskbar*.
3. To remove the app completely: exit it, turn off "Start with Windows" (or delete the `Run` value
   above), and delete `%AppData%\OledSplitTaskbar`.

## Build

Requires the .NET 8 SDK.

```
dotnet build -c Release
```

Output: `bin\Release\net8.0-windows\OledSplitTaskbar.exe`. For the single-file exe used in releases
(needs the .NET 8 Desktop Runtime installed):

```
dotnet publish -c Release -r win-x64
```

Output: `bin\Release\net8.0-windows\win-x64\publish\OledSplitTaskbar.exe`.

## Manual test checklist

1. Start with global auto-hide ON. Confirm the LCD taskbar stays visible and a maximized window (e.g. Discord)
   stops above it. Exit and confirm auto-hide is ON again.
2. Check the OLED. The taskbar hides, and a maximized window fills the whole monitor.
3. Move to the bottom edge. The taskbar appears **over** the window, and the window does not resize.
   Move away. It hides after ~0.4 s.
4. Reveal the taskbar and open Start, search, a jump list (right-click an app), a thumbnail preview, the tray
   overflow, quick settings and the calendar. The taskbar must stay up while each is open.
5. Wait a few minutes with the taskbar hidden. Check `log.txt` for "work area was … expanding" lines, which
   show how often Explorer fights back.
6. Restart Explorer (Task Manager → Windows Explorer → Restart). The taskbar is re-hidden within ~1 s.
7. Unplug/replug the OLED, change its resolution or scaling, and sleep/wake. The selection survives, and the taskbar is re-hidden.
8. Kill the app in Task Manager. Taskbars stay hidden until you start it again, and the next launch restores first.

## Known limitations

- **Explorer can still reset the work area** whenever something else makes it recompute (another app
  broadcasting a settings change, taskbar settings changes, display changes). The app re-applies
  quietly within ~150 ms, so a maximized window may occasionally shrink and grow once. If it happens
  more than 10 times in 10 s, the app backs off to every 3 s (logged).
- **Cursor freezing visually (OLED on an RX 7900 XT at 240 Hz).** With the work area expanded to
  the full monitor, a maximized window covers every pixel. Once it's the foreground window, Windows and the
  GPU driver can treat it as a full-screen app (independent flip / overlay planes, VRR), which on some
  drivers freezes the drawn cursor while input keeps working. It wasn't seen on the integrated-GPU 100 Hz monitor.
  The "Cursor-freeze guard" (default on) stops the work area 1 px short of the edge, so no maximized window
  covers the whole monitor. **Confirmed by A/B test:** the cursor freezes with the guard off and not with it on.
  The exact mechanism is unconfirmed: a DXGI `GetFrameStatisticsMedia` probe reported "composed" in every case,
  including a borderless full-screen positive control, so it couldn't show the mode switch.
  Keep the guard on unless your setup doesn't need it.
- **Elevated (admin) windows** can't be moved by a non-elevated app (UIPI). If one is maximized when the
  work area changes, it keeps its old size until you re-maximize it.
- **Maximized windows are re-fitted by geometry.** Windows whose edges were more than 32 px from the old
  work area are left alone, on the assumption that the app already handled it.
- **The hidden taskbar is transparent, not gone.** Explorer thinks it's visible, so it won't pop it up
  for notifications or flashing buttons the way native auto-hide does. Start/search/Win+T do reveal it,
  through foreground detection. Keyboard focus can still land on it (e.g. Win+T) while it's transparent.
- **After a hard kill** (Task Manager) the taskbar stays transparent until the app is started again. The
  next launch restores it from `recovery.json` first. If you uninstall after a hard kill, restarting
  Explorer also clears it, because the new taskbar window is created fresh.
- **Windows 11.**
  - The taskbar is XAML hosted in `Shell_TrayWnd` / `Shell_SecondaryTrayWnd`. Layered alpha on
    the top-level window applies to the XAML content too (verified on build 26300).
  - Start and search run in separate processes (`StartMenuExperienceHost`, `SearchHost`).
  - Jump lists, previews and the taskbar context menu use `XamlExplorerHostIslandWindow` /
    `Xaml_WindowedPopupClass`; the tray overflow uses `TopLevelWindowForOverflowXamlIsland`.
  - These names change between builds; the detector checks a union of known names. A popup it doesn't
    recognise means the taskbar may hide while that popup is open.
  - Only the bottom edge is supported by Windows 11 itself.
- **Windows 10.** Start/search are `Windows.UI.Core.CoreWindow` (StartMenuExperienceHost / SearchApp).
  Thumbnails are `TaskListThumbnailWnd`, and the overflow is `NotifyIconOverflowWindow`. Top/left/right taskbars are supported.
- **Keyboard focus.** If you click empty taskbar space, it stays up until focus moves elsewhere
  (same as Windows' own auto-hide).
- **Full-screen apps.** A hidden taskbar can still be revealed over a game by touching the bottom edge.
- **Ctrl+C** only applies if the process is attached to a console. As a tray app it normally isn't;
  closing via Exit, logoff and shutdown are the normal paths.
- **"Show taskbar on all displays".** If it's off, secondary monitors have no taskbar and there is
  nothing to hide on them.
- **Global setting while running.** Turning global auto-hide back on in Settings while the app runs is
  undone by the app (logged). Exit the app first if you want Windows' own behaviour.
- **Undocumented behaviour.** The approach depends on how Explorer currently reacts to window and
  work-area changes. That isn't a documented contract, and a Windows update could change it.

## Privacy

The app makes **no network connections** and collects no telemetry. Everything it writes stays in
`%AppData%\OledSplitTaskbar` on your PC:

- `settings.json`: your monitor selections (monitor device paths and friendly names) and options.
- `recovery.json`: the original state to restore. It only exists while the app is running or after an unclean exit.
- `log.txt` (rotated at 1 MB to `log.txt.old`): diagnostics such as monitor names and geometry,
  taskbar window handles, and reveal/hide events. Review it before sharing it in a bug report.

## License

Copyright (c) 2026 Kevin Guzman.

Released under the [MIT License](LICENSE).

## Disclaimer

**Beta software, provided "AS IS", without warranty of any kind. Use at your own risk.** To the maximum
extent permitted by law, the author and contributors are not liable for any damage or loss arising from
its use, including display burn-in, data loss or system instability. It does not guarantee protection
against burn-in.

The full terms are in **[DISCLAIMER.md](DISCLAIMER.md)**, which adds to the [MIT License](LICENSE).
The app asks you to accept them on first launch.

This is an independent project. It is not affiliated with, endorsed by, or sponsored by Microsoft
Corporation, AMD or any display manufacturer. Microsoft and Windows are trademarks of the Microsoft group
of companies. Other product names are used only to describe compatibility and belong to their
respective owners.
