using AltTabPlus.Diagnostics;
using AltTabPlus.Grouping;
using AltTabPlus.Hooking;
using AltTabPlus.I18n;
using AltTabPlus.Native;
using AltTabPlus.Settings;
using AltTabPlus.Switching;
using AltTabPlus.UI;
using AltTabPlus.Windows;

namespace AltTabPlus;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new AppHost());
    }
}

internal sealed class AppHost : ApplicationContext
{
    private readonly AppSettings _settings;
    private readonly Icon _icon;
    private readonly KeyboardHook _hook;
    private readonly SettingsForm _settingsForm;
    private readonly NotifyIcon _tray;
    private readonly HotCornerWatcher _hotCorners;
    private SwitcherOverlayForm? _overlay;
    private MultiMonitorSwitcher? _multiOverlay;
    private bool _excludeOtherDesktopsForSwitcher;
    private bool _commitOnAltRelease;
    private System.Windows.Forms.Timer? _refreshTimer;

    public AppHost()
    {
        _settings = AppSettings.Load();
        _settings.LaunchOnStartup = StartupRegistration.IsEnabled();
        _icon = AppIcon.Create();

        _hook = new KeyboardHook { ReplaceAltTab = _settings.ReplaceAltTab };
        _hook.SwitcherOpenRequested += OpenSwitcher;
        _hook.StepRequested += reverse =>
        {
            if (_multiOverlay is not null) _multiOverlay.Step(reverse);
            else _overlay?.Step(reverse);
        };
        _hook.MoveRequested += (dx, dy) =>
        {
            if (_multiOverlay is not null) _multiOverlay.MoveSelection(dx, dy);
            else _overlay?.MoveSelection(dx, dy);
        };
        _hook.SwitcherCommitRequested += () => CommitSwitcher();
        _hook.BackRequested += OnBack;
        _hook.ExpandRequested += () =>
        {
            if (_multiOverlay is not null) _multiOverlay.NextMonitor();
            else _overlay?.ExpandSelected();
        };
        _hook.CloseRequested += () =>
        {
            if (_multiOverlay is not null) _multiOverlay.CloseSelected();
            else _overlay?.CloseSelected();
        };
        _hook.FilterCharRequested += ch =>
        {
            if (_multiOverlay is not null) _multiOverlay.AppendFilter(ch);
            else _overlay?.AppendFilter(ch);
        };
        _hook.FilterBackspaceRequested += () =>
        {
            if (_multiOverlay is not null) _multiOverlay.BackspaceFilter();
            else _overlay?.BackspaceFilter();
        };
        _hook.SameAppCycleRequested += CycleSameApp;

        _settingsForm = new SettingsForm(_settings, _icon);
        _settingsForm.SettingsChanged += ApplySettings;

        _tray = new NotifyIcon
        {
            Icon = _icon,
            Text = Loc.TrayTooltip,
            Visible = true,
            ContextMenuStrip = BuildTrayMenu(),
        };
        _tray.DoubleClick += (_, _) => _settingsForm.Reveal();

        _hotCorners = new HotCornerWatcher
        {
            ShouldIgnore = () => _overlay is { Visible: true } || _multiOverlay is { Visible: true },
        };
        _hotCorners.SwitcherRequested += OpenFromHotCorner;

        try
        {
            _hook.Install();
            Log.Write("Program: keyboard hook installed");
        }
        catch (Exception ex)
        {
            Log.Write($"Program: hook install FAILED: {ex}");
            MessageBox.Show(
                Loc.HookInstallFailed(ex.Message),
                "AltTabPlus",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }

        ApplySettings();
    }

    private void ApplySettings()
    {
        _hook.ReplaceAltTab = _settings.ReplaceAltTab;
        if (!_hook.ApplyCustomHotkey(_settings) && _settings.HasCustomHotkey)
        {
            MessageBox.Show(
                Loc.HotkeyInUse,
                "AltTabPlus",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }

        _hotCorners.Apply(_settings);
        _settingsForm.ApplyTaskbarPresence();
    }

    private void OpenFromHotCorner()
    {
        OpenSwitcher("hot-corner");
        if (_overlay is not null || _multiOverlay is not null)
        {
            _commitOnAltRelease = false;
            _hook.NotifyOpened();
        }
    }

    private void OpenSwitcher(string source)
    {
        _commitOnAltRelease = source == "alt-tab";
        var foreground = NativeMethods.GetForegroundWindow();
        Log.Write($"Program: request source={source} foreground=0x{foreground:X} "
            + $"foregroundDesktop={VirtualDesktop.GetId(foreground):N} replaceAltTab={_settings.ReplaceAltTab}");
        _excludeOtherDesktopsForSwitcher = false;
        var screens = Screen.AllScreens;
        var useMultipleMonitors = _settings.MultiMonitorSwitcher && !_settings.CurrentMonitorOnly && screens.Length > 1;
        var targets = BuildSwitcherTargets(useMultipleMonitors);
        Log.Write($"Program: open — {targets.Count} tiles");
        if (targets.Count == 0)
        {
            _hook.NotifyClosed();
            return;
        }

        _overlay?.Close();
        _overlay = null;
        _multiOverlay?.Dispose();
        _multiOverlay = null;
        if (useMultipleMonitors)
        {
            var monitors = GetMonitors(screens);
            var handles = monitors.Select(m => m.Handle).ToHashSet();
            if (targets.All(t => handles.Contains(t.Windows[0].MonitorHandle)))
            {
                NativeMethods.GetCursorPos(out var point);
                var activeMonitor = NativeMethods.MonitorFromPoint(point, NativeMethods.MONITOR_DEFAULTTONEAREST);
                _multiOverlay = new MultiMonitorSwitcher(monitors, targets, activeMonitor, foreground);
                _multiOverlay.TileActivated += CommitSwitcher;
                _multiOverlay.CloseRequested += ScheduleRefresh;
                _multiOverlay.Show();
                return;
            }

            Log.Write("Program: a window monitor is unavailable; using one switcher");
            _tray.ShowBalloonTip(5000, "AltTabPlus", Loc.MonitorUnavailable, ToolTipIcon.Warning);
        }

        _overlay = new SwitcherOverlayForm(targets);
        _overlay.TileActivated += CommitSwitcher;
        _overlay.CloseRequested += ScheduleRefresh;
        _overlay.Show();
    }

    private void OnBack()
    {
        if ((_multiOverlay?.TryBack() ?? _overlay?.TryBack()) == true)
        {
            return;
        }

        CancelSwitcher();
    }

    private void CycleSameApp(bool reverse)
    {
        if (_multiOverlay is not null)
        {
            _multiOverlay.StepSameApp(reverse);
            return;
        }

        if (_overlay is not null)
        {
            _overlay.StepSameApp(reverse);
            return;
        }

        var windows = WindowEnumerator.GetAltTabWindows(CreateQuery());
        if (windows.Count == 0)
        {
            return;
        }

        var foreground = NativeMethods.GetForegroundWindow();
        var current = windows.FirstOrDefault(w => w.Handle == foreground) ?? windows[0];
        var same = windows.Where(w => w.ProcessId == current.ProcessId).OrderBy(w => w.ZOrder).ToList();
        if (same.Count < 2)
        {
            return;
        }

        var index = Math.Max(0, same.FindIndex(w => w.Handle == current.Handle));
        var next = same[(index + (reverse ? -1 : 1) + same.Count) % same.Count];
        ForegroundActivator.ActivateMany(new[] { next.Handle });
    }

    private void CommitSwitcher() => CommitSwitcher(null);

    private void CommitSwitcher(SwitchTarget? target)
    {
        if (!HasCommitTarget(target))
        {
            Log.Write("Program: commit ignored because the active switcher has no window to activate");
            _hook.NotifyOpened(_commitOnAltRelease);
            return;
        }

        var current = _overlay;
        var multi = _multiOverlay;
        _overlay = null;
        _multiOverlay = null;
        _hook.NotifyClosed();
        current?.Commit(target);
        multi?.Commit(target);
        current?.Close();
        multi?.Dispose();
    }

    private bool HasCommitTarget(SwitchTarget? target)
    {
        if (target is not null)
        {
            return target.Windows.Count > 0;
        }

        if (_multiOverlay is not null)
        {
            return _multiOverlay.HasSelection;
        }

        return _overlay?.HasSelection == true;
    }

    private void CancelSwitcher()
    {
        _overlay?.Close();
        _multiOverlay?.Dispose();
        _overlay = null;
        _multiOverlay = null;
        _hook.NotifyClosed();
    }

    private void ScheduleRefresh()
    {
        _refreshTimer?.Stop();
        _refreshTimer?.Dispose();
        _refreshTimer = new System.Windows.Forms.Timer { Interval = 120 };
        _refreshTimer.Tick += (_, _) =>
        {
            _refreshTimer.Stop();
            RefreshOverlay();
        };
        _refreshTimer.Start();
    }

    private void RefreshOverlay()
    {
        if (_overlay is null && _multiOverlay is null)
        {
            return;
        }

        var targets = BuildSwitcherTargets(_multiOverlay is not null);
        if (targets.Count == 0)
        {
            CancelSwitcher();
            return;
        }

        if (_multiOverlay is not null)
        {
            if (!_multiOverlay.CanDisplay(GetMonitors(Screen.AllScreens), targets))
            {
                Log.Write("Program: monitor configuration changed while the switcher was open");
                _tray.ShowBalloonTip(5000, "AltTabPlus", Loc.MonitorConfigurationChanged, ToolTipIcon.Warning);
                CancelSwitcher();
                return;
            }

            _multiOverlay.Reload(targets);
        }
        else
        {
            _overlay?.Reload(targets);
        }
    }

    private static MultiMonitorSwitcher.Monitor[] GetMonitors(IEnumerable<Screen> screens) =>
        screens.Select(screen =>
        {
            var bounds = screen.Bounds;
            var point = new NativeMethods.POINT { X = bounds.Left + bounds.Width / 2, Y = bounds.Top + bounds.Height / 2 };
            return new MultiMonitorSwitcher.Monitor(
                NativeMethods.MonitorFromPoint(point, NativeMethods.MONITOR_DEFAULTTONEAREST), screen.WorkingArea);
        }).ToArray();

    private List<SwitchTarget> BuildSwitcherTargets(bool multiMonitor = false)
    {
        var query = CreateQuery();
        Log.Write($"Program: query includeOther={query.IncludeOtherDesktops} includeHidden={query.IncludeHidden} "
            + $"currentMonitorOnly={query.CurrentMonitorOnly} monitor=0x{query.Monitor:X}");
        var windows = WindowEnumerator.GetAltTabWindows(query);
        if (multiMonitor && !_excludeOtherDesktopsForSwitcher
            && OtherDesktopLocationUnavailable(windows,
                hwnd => NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONULL)))
        {
            _excludeOtherDesktopsForSwitcher = true;
            Log.Write("Program: other-desktop window location unavailable; excluding other desktops for this switcher");
            _tray.ShowBalloonTip(5000, "AltTabPlus", Loc.OtherDesktopMonitorUnknown, ToolTipIcon.Warning);
        }

        if (multiMonitor && _excludeOtherDesktopsForSwitcher)
        {
            windows = windows.Where(w => !w.IsOnOtherDesktop).ToList();
        }
        var other = windows.Count(w => w.IsOnOtherDesktop);
        Log.Write($"Program: enum {windows.Count} windows ({other} other desktop, includeOther={_settings.ShowOtherDesktops})");
        var groups = SnapGroupDetector.DetectGroups(windows);
        var grouped = new HashSet<WindowInfo>(groups.SelectMany(g => g));
        var targets = new List<SwitchTarget>();
        targets.AddRange(groups.Select(g => new SwitchTarget { IsGroup = true, Windows = g }));
        targets.AddRange(windows
            .Where(w => !grouped.Contains(w))
            .Select(w => new SwitchTarget { IsGroup = false, Windows = new List<WindowInfo> { w } }));
        return targets.OrderBy(t => t.Windows.Min(w => w.ZOrder)).ToList();
    }

    internal static bool OtherDesktopLocationUnavailable(
        IEnumerable<WindowInfo> windows, Func<IntPtr, IntPtr> monitorFromWindow) =>
        windows.Any(window => window.IsOnOtherDesktop
            && (window.DesktopId == VirtualDesktop.UnknownOther || monitorFromWindow(window.Handle) == IntPtr.Zero));

    private WindowQuery CreateQuery()
    {
        NativeMethods.GetCursorPos(out var point);
        return new WindowQuery
        {
            IncludeHidden = _settings.ShowHiddenWindows,
            IncludeOtherDesktops = _settings.ShowOtherDesktops,
            CurrentMonitorOnly = _settings.CurrentMonitorOnly,
            Monitor = NativeMethods.MonitorFromPoint(point, NativeMethods.MONITOR_DEFAULTTONEAREST),
            IncludeSettingsWindow = _settings.ShowSettingsInSwitcher,
            SettingsWindow = _settingsForm.IsHandleCreated ? _settingsForm.Handle : IntPtr.Zero,
            IgnoredProcesses = new HashSet<string>(_settings.IgnoredProcesses, StringComparer.OrdinalIgnoreCase),
        };
    }

    private ContextMenuStrip BuildTrayMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(Loc.TraySettings, null, (_, _) => _settingsForm.Reveal());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Loc.TrayQuit, null, (_, _) => ExitThread());
        return menu;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _refreshTimer?.Dispose();
            _overlay?.Close();
            _multiOverlay?.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
            _settingsForm.Dispose();
            _hotCorners.Dispose();
            _hook.Dispose();
            _icon.Dispose();
        }

        base.Dispose(disposing);
    }
}
