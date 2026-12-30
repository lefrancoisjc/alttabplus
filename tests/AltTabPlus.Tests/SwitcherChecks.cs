using System.Reflection;
using System.Runtime.InteropServices;
using AltTabPlus.Hooking;
using AltTabPlus.Native;
using AltTabPlus.Switching;
using AltTabPlus.UI;
using AltTabPlus.Windows;

namespace AltTabPlus.Tests;

internal static partial class Program
{
    private static void CheckSwitcherNavigation()
    {
        using var fixture = new SwitcherFixture();
        var overlay = fixture.Overlay;
        var group = fixture.Targets[3];
        SelectTarget(overlay, group);
        overlay.MoveSelection(0, 1);
        Require(OverlayField<SwitchTarget?>(overlay, "_expanded") == group, "Down enters selected group");
        overlay.Step(false);
        overlay.MoveSelection(0, -1);
        Require(OverlayField<SwitchTarget?>(overlay, "_expanded") is null
            && SelectedTarget(overlay) == group && !overlay.IsDisposed,
            "Up returns from any member to the same parent without closing");

        SelectTarget(overlay, fixture.Targets[0]);
        var columns = OverlayField<int>(overlay, "_columns");
        overlay.MoveSelection(0, -1);
        var lastRowStart = (fixture.Targets.Count - 1) / columns * columns;
        Require(SelectedTarget(overlay) == fixture.Targets[lastRowStart], "Up at root keeps vertical grid navigation");

        SelectTarget(overlay, group);
        Require(overlay.ExpandSelected(), "Space expansion path remains available on the default overlay");
        foreach (var ch in group.Windows[0].Title)
        {
            overlay.AppendFilter(ch);
        }

        Require(overlay.TryBack() && OverlayField<SwitchTarget?>(overlay, "_expanded") == group
            && OverlayField<string>(overlay, "_filter").Length == 0, "Escape clears filter before leaving group");
        Require(overlay.TryBack() && SelectedTarget(overlay) == group, "Escape returns to the selected parent");
        Require(!overlay.TryBack(), "Escape at root still delegates closing to host");

        overlay.ExpandSelected();
        overlay.AppendFilter('~');
        Require(OverlayField<List<SwitchTarget>>(overlay, "_view").Count == 0, "empty filtered detail view prepared");
        overlay.MoveSelection(0, -1);
        Require(OverlayField<SwitchTarget?>(overlay, "_expanded") is null && !overlay.IsDisposed,
            "Up exits even an empty filtered group without closing");
        overlay.TryBack();

        SelectTarget(overlay, group);
        overlay.ExpandSelected();
        var reloaded = fixture.Targets.Select(t => new SwitchTarget
        {
            IsGroup = t.IsGroup,
            Windows = t.Windows.ToList(),
        }).ToList();
        overlay.Reload(reloaded);
        overlay.MoveSelection(0, -1);
        Require(SelectedTarget(overlay) == reloaded[3], "Up restores parent after refresh replaces target objects");
    }

    private static void CheckSwitcherClicks()
    {
        using var fixture = new SwitcherFixture();
        var overlay = fixture.Overlay;
        var activations = new List<SwitchTarget>();
        overlay.TileActivated += activations.Add;
        foreach (var index in new[] { 3, 4, 5 })
        {
            var group = fixture.Targets[index];
            var cells = PreviewCells(overlay, index);
            var tile = OverlayField<List<Rectangle>>(overlay, "_tileRects")[index];
            foreach (var point in new[]
            {
                Center(cells[0]),
                new Point(tile.Left + 10, tile.Top + 8),
                new Point(tile.Left + 10, tile.Bottom + 12),
            })
            {
                var previousCount = activations.Count;
                if (OverlayField<SwitchTarget?>(overlay, "_expanded") is not null)
                {
                    overlay.TryBack();
                }

                SendMouse(overlay, "OnMouseDown", point, MouseButtons.Left);
                Require(activations.Count == previousCount
                    && OverlayField<SwitchTarget?>(overlay, "_expanded") == group,
                    $"left click expands the {cells.Length}-window group instead of activating it");
                overlay.TryBack();
            }
        }

        var before = activations.Count;
        var selected = SelectedTarget(overlay);
        SendMouse(overlay, "OnMouseDown", Point.Empty, MouseButtons.Left);
        Require(activations.Count == before && SelectedTarget(overlay) == selected, "background click does nothing");
        SendMouse(overlay, "OnMouseDown", Center(PreviewCells(overlay, 0)[0]), MouseButtons.Left);
        Require(activations[^1] == fixture.Targets[0], "single-window tile activation unchanged");

        SelectTarget(overlay, fixture.Targets[3]);
        overlay.ExpandSelected();
        SendMouse(overlay, "OnMouseDown", Center(PreviewCells(overlay, 1)[0]), MouseButtons.Left);
        Require(!activations[^1].IsGroup
            && activations[^1].Windows.SequenceEqual(new[] { fixture.Targets[3].Windows[1] }),
            "detail-view click still activates its individual window");
        overlay.TryBack();

        var closeRequests = 0;
        overlay.CloseRequested += () => closeRequests++;
        before = activations.Count;
        SendMouse(overlay, "OnMouseDown", Center(PreviewCells(overlay, 4)[1]), MouseButtons.Middle);
        Require(closeRequests == 1 && activations.Count == before
            && fixture.Targets[4].Windows.All(w => !NativeMethods.IsWindow(w.Handle)),
            "middle click on a preview still closes its entire group without activation");
    }

    private static void CheckSwitcherHover()
    {
        using var fixture = new SwitcherFixture();
        var overlay = fixture.Overlay;
        var activations = 0;
        overlay.TileActivated += _ => activations++;
        SelectTarget(overlay, fixture.Targets[3]);
        SendMouse(overlay, "OnMouseMove", Center(PreviewCells(overlay, 4)[1]));
        Require(OverlayField<int>(overlay, "_hoveredTile") == 4 && OverlayField<int>(overlay, "_hoveredWindow") == 1
            && SelectedTarget(overlay) == fixture.Targets[3] && activations == 0,
            "hover identifies preview without changing keyboard selection or activating");
        Require(OverlayField<ToolTip>(overlay, "_previewToolTip").GetToolTip(overlay)
            == fixture.Targets[4].Windows[1].Title, "preview tooltip identifies its window, including fallback icons");

        overlay.Step(false);
        Require(SelectedTarget(overlay) == fixture.Targets[4]
            && OverlayField<int>(overlay, "_hoveredTile") == -1, "keyboard navigation clears hover and keeps its selection");
        SendMouse(overlay, "OnMouseMove", Center(PreviewCells(overlay, 5)[2]));
        typeof(Control).GetMethod("OnMouseLeave", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(overlay, new object[] { EventArgs.Empty });
        Require(OverlayField<int>(overlay, "_hoveredTile") == -1 && SelectedTarget(overlay) == fixture.Targets[4],
            "leaving overlay clears hover without moving keyboard selection");

        SendMouse(overlay, "OnMouseMove", Center(PreviewCells(overlay, 5)[2]));
        overlay.AppendFilter('~');
        Require(OverlayField<int>(overlay, "_hoveredTile") == -1
            && OverlayField<int>(overlay, "_hoveredWindow") == -1 && activations == 0,
            "filtering clears stale preview hover safely");
    }

    private static void CheckMultiMonitorSwitcher()
    {
        using var fixture = new SwitcherFixture();
        var firstMonitor = new IntPtr(11);
        var secondMonitor = new IntPtr(22);
        var emptyMonitor = new IntPtr(33);
        var monitors = new[]
        {
            new MultiMonitorSwitcher.Monitor(firstMonitor, new Rectangle(-20000, 0, 1920, 1080)),
            new MultiMonitorSwitcher.Monitor(secondMonitor, new Rectangle(-18000, 0, 1280, 720)),
            new MultiMonitorSwitcher.Monitor(emptyMonitor, new Rectangle(-16000, 0, 1280, 720)),
        };
        var targets = new[]
        {
            OnMonitor(fixture.Targets[0], firstMonitor),
            OnMonitor(fixture.Targets[1], firstMonitor, true, Guid.NewGuid()),
            OnMonitor(fixture.Targets[2], secondMonitor),
            OnMonitor(fixture.Targets[3], secondMonitor),
        }.ToList();
        using var switcher = new MultiMonitorSwitcher(monitors, targets, firstMonitor, targets[0].Windows[0].Handle);
        var overlays = (List<(MultiMonitorSwitcher.Monitor Monitor, SwitcherOverlayForm Overlay)>)
            typeof(MultiMonitorSwitcher).GetField("_overlays", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(switcher)!;
        var first = overlays[0].Overlay;
        var second = overlays[1].Overlay;
        var empty = overlays[2].Overlay;

        Require(OverlayField<bool>(first, "_active") && !OverlayField<bool>(second, "_active"),
            "cursor monitor is initially active");
        using (var activeImage = new Bitmap(first.Width, first.Height))
        using (var inactiveImage = new Bitmap(second.Width, second.Height))
        {
            first.DrawToBitmap(activeImage, first.ClientRectangle);
            second.DrawToBitmap(inactiveImage, second.ClientRectangle);
            var activePixel = activeImage.GetPixel(30, 4);
            var inactivePixel = inactiveImage.GetPixel(30, 4);
            Require(activePixel.B - activePixel.R > 70 && inactivePixel.B - inactivePixel.R < 20,
                "only the active overlay draws the blue outer border");
        }
        Require(SelectedTarget(first) == targets[1] && SelectedTarget(second) == targets[2],
            "initial selection skips foreground only on its own monitor");
        Require(first.Left >= monitors[0].WorkArea.Left && first.Right <= monitors[0].WorkArea.Right
            && second.Left >= monitors[1].WorkArea.Left && second.Right <= monitors[1].WorkArea.Right,
            "each overlay is laid out on its assigned monitor");
        Require(SelectedTarget(empty) is null && switcher.CanDisplay(monitors, targets),
            "empty monitors have an overlay without a selection");
        typeof(MultiMonitorSwitcher).GetMethod("SetActive", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(switcher, new object[] { 2 });
        Require(OverlayField<bool>(empty, "_active") && !switcher.HasSelection,
            "an empty active monitor has nothing to commit");
        switcher.NextMonitor();
        Require(OverlayField<bool>(first, "_active") && switcher.HasSelection,
            "leaving the empty monitor restores a commit target");

        switcher.NextMonitor();
        Require(!OverlayField<bool>(first, "_active") && OverlayField<bool>(second, "_active"),
            "Space changes the active monitor only in multi-monitor mode");
        Require(second.ExpandSelected() && OverlayField<SwitchTarget?>(second, "_expanded") == targets[3],
            "a group can still be expanded while multi-monitor mode is on");
        switcher.TryBack();
        switcher.NextMonitor();
        Require(OverlayField<bool>(first, "_active") && !OverlayField<bool>(empty, "_active"),
            "Space skips an empty monitor");
        switcher.NextMonitor();
        Require(OverlayField<bool>(second, "_active"), "Space returns to the next monitor that has windows");
        switcher.Step(false);
        Require(SelectedTarget(second) == targets[3], "keyboard navigation targets the active monitor");
        SendMouse(first, "OnMouseMove", Center(PreviewCells(first, 0)[0]));
        Require(OverlayField<bool>(second, "_active") && SelectedTarget(second) == targets[3],
            "mouse hover does not override keyboard monitor selection");
        switcher.NextMonitor();
        switcher.NextMonitor();
        Require(OverlayField<bool>(second, "_active") && SelectedTarget(second) == targets[3],
            "cycling across monitors preserves each selection");

        switcher.MoveSelection(0, 1);
        Require(OverlayField<SwitchTarget?>(second, "_expanded") == targets[3],
            "Down expands a group in multi-monitor mode");
        Require(switcher.TryBack() && SelectedTarget(second) == targets[3],
            "Escape returns to the group on the active monitor");

        foreach (var ch in "Target 2")
        {
            switcher.AppendFilter(ch);
        }

        Require(OverlayField<List<SwitchTarget>>(first, "_view").Count == 0
            && OverlayField<List<SwitchTarget>>(second, "_view").SequenceEqual(new[] { targets[2] })
            && OverlayField<string>(empty, "_filter") == "Target 2",
            "search filters every monitor, including empty ones");
        Require(switcher.TryBack() && OverlayField<string>(first, "_filter") == string.Empty
            && OverlayField<string>(second, "_filter") == string.Empty,
            "Escape clears the shared filter on every monitor");

        var activated = new List<SwitchTarget>();
        switcher.TileActivated += activated.Add;
        SendMouse(first, "OnMouseDown", Center(PreviewCells(first, 0)[0]), MouseButtons.Left);
        Require(OverlayField<bool>(first, "_active") && activated.SequenceEqual(new[] { targets[0] }),
            "clicking a single window on an inactive overlay activates that window");
        switcher.Reload(targets);
        Require(SelectedTarget(first) == targets[0], "refresh preserves the active monitor selection");
        Require(!switcher.CanDisplay(monitors[..2], targets)
            && !switcher.CanDisplay(monitors, new[] { OnMonitor(fixture.Targets[0], new IntPtr(99)) }),
            "changed or unknown monitor configurations are rejected");
        Require(targets[1].Windows[0].IsOnOtherDesktop
            && !AppHost.OtherDesktopLocationUnavailable(targets.SelectMany(t => t.Windows), _ => firstMonitor)
            && AppHost.OtherDesktopLocationUnavailable(targets.SelectMany(t => t.Windows), _ => IntPtr.Zero)
            && AppHost.OtherDesktopLocationUnavailable(
                OnMonitor(fixture.Targets[0], secondMonitor, true, VirtualDesktop.UnknownOther).Windows, _ => secondMonitor),
            "other desktops are included only when their desktop and monitor are identifiable");

        CheckMultiMonitorHotkeys(switcher, first, second);
        CheckMultiMonitorTraversal(monitors, targets);
        switcher.Show();
        var windows = WindowEnumerator.GetAltTabWindows();
        Require(overlays.All(item => NativeMethods.IsWindowVisible(item.Overlay.Handle)
            && windows.All(window => window.Handle != item.Overlay.Handle)),
            "all visible overlays remain excluded from the switcher");

        var screens = Screen.AllScreens;
        if (screens.Length >= 2)
        {
            var actualMonitors = screens.Take(2).Select(screen =>
            {
                var b = screen.Bounds;
                var point = new NativeMethods.POINT { X = b.Left + b.Width / 2, Y = b.Top + b.Height / 2 };
                return new MultiMonitorSwitcher.Monitor(
                    NativeMethods.MonitorFromPoint(point, NativeMethods.MONITOR_DEFAULTTONEAREST), screen.WorkingArea);
            }).ToArray();
            var actualTargets = new[]
            {
                OnMonitor(fixture.Targets[0], actualMonitors[0].Handle),
                OnMonitor(fixture.Targets[1], actualMonitors[1].Handle),
            }.ToList();
            using var actual = new MultiMonitorSwitcher(actualMonitors, actualTargets, actualMonitors[1].Handle, IntPtr.Zero);
            var actualOverlays = (List<(MultiMonitorSwitcher.Monitor Monitor, SwitcherOverlayForm Overlay)>)
                typeof(MultiMonitorSwitcher).GetField("_overlays", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(actual)!;
            Require(actualOverlays.All(item => item.Monitor.WorkArea.Contains(
                    new Point(item.Overlay.Left + item.Overlay.Width / 2, item.Overlay.Top + item.Overlay.Height / 2)))
                && OverlayField<bool>(actualOverlays[0].Overlay, "_active"),
                "overlays use the actual monitors and select the most recent target's screen");
        }
    }

    private static void CheckMultiMonitorTraversal(
        MultiMonitorSwitcher.Monitor[] monitors, List<SwitchTarget> targets)
    {
        var reordered = new List<SwitchTarget> { targets[0], targets[2], targets[1], targets[3] };
        using var switcher = new MultiMonitorSwitcher(monitors, reordered, monitors[0].Handle, targets[0].Windows[0].Handle);
        var overlays = (List<(MultiMonitorSwitcher.Monitor Monitor, SwitcherOverlayForm Overlay)>)
            typeof(MultiMonitorSwitcher).GetField("_overlays", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(switcher)!;
        var first = overlays[0].Overlay;
        var second = overlays[1].Overlay;
        Require(OverlayField<bool>(second, "_active") && SelectedTarget(second) == targets[2],
            "initial selection uses the globally most recent target other than foreground");

        switcher.Step(false);
        Require(SelectedTarget(second) == targets[3], "Tab advances within the active monitor");
        switcher.Step(false);
        Require(OverlayField<bool>(first, "_active") && SelectedTarget(first) == targets[0],
            "Tab skips empty monitors and wraps to the first target on the next screen");
        switcher.Step(true);
        Require(OverlayField<bool>(second, "_active") && SelectedTarget(second) == targets[3],
            "reverse Tab crosses to the last target on the previous screen");
        switcher.MoveSelection(1, 0);
        Require(OverlayField<bool>(first, "_active") && SelectedTarget(first) == targets[0],
            "right arrow crosses monitor boundaries");
        switcher.MoveSelection(-1, 0);
        Require(OverlayField<bool>(second, "_active") && SelectedTarget(second) == targets[3],
            "left arrow crosses monitor boundaries in reverse");
        switcher.MoveSelection(0, 1);
        var expandedSelection = SelectedTarget(second);
        switcher.Step(false);
        Require(OverlayField<bool>(second, "_active") && SelectedTarget(second) != expandedSelection,
            "Tab remains inside an expanded group");
        switcher.TryBack();

        foreach (var ch in "Target 1")
        {
            switcher.AppendFilter(ch);
        }

        switcher.Step(false);
        Require(OverlayField<bool>(first, "_active") && SelectedTarget(first) == targets[1],
            "navigation skips screens with no search results");
        switcher.Step(false);
        Require(OverlayField<bool>(first, "_active") && SelectedTarget(first) == targets[1],
            "navigation wraps safely when only one screen has results");
        switcher.TryBack();

        using var single = new MultiMonitorSwitcher(monitors, new List<SwitchTarget> { targets[0] },
            monitors[1].Handle, targets[0].Windows[0].Handle);
        var singleOverlays = (List<(MultiMonitorSwitcher.Monitor Monitor, SwitcherOverlayForm Overlay)>)
            typeof(MultiMonitorSwitcher).GetField("_overlays", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(single)!;
        Require(OverlayField<bool>(singleOverlays[0].Overlay, "_active")
            && SelectedTarget(singleOverlays[0].Overlay) == targets[0],
            "the foreground remains selectable when it is the only target");
    }

    private static void CheckMultiMonitorHotkeys(
        MultiMonitorSwitcher switcher, SwitcherOverlayForm first, SwitcherOverlayForm second)
    {
        using var hook = new KeyboardHook();
        var commits = 0;
        hook.ExpandRequested += switcher.NextMonitor;
        hook.SwitcherCommitRequested += () => commits++;
        var callback = typeof(KeyboardHook).GetMethod("HookCallback", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var data = Marshal.AllocHGlobal(Marshal.SizeOf<NativeMethods.KBDLLHOOKSTRUCT>());
        try
        {
            void Key(int vk, int message)
            {
                Marshal.StructureToPtr(new NativeMethods.KBDLLHOOKSTRUCT { vkCode = (uint)vk }, data, false);
                callback.Invoke(hook, new object[] { 0, new IntPtr(message), data });
            }

            Key(NativeMethods.VK_MENU, NativeMethods.WM_SYSKEYDOWN);
            Key(NativeMethods.VK_TAB, NativeMethods.WM_SYSKEYDOWN);
            Key(NativeMethods.VK_SPACE, NativeMethods.WM_SYSKEYDOWN);
            Require(!OverlayField<bool>(first, "_active") && OverlayField<bool>(second, "_active"),
                "Space from the keyboard hook changes the monitor");
            Key(NativeMethods.VK_MENU, NativeMethods.WM_SYSKEYUP);
            Require(commits == 1, "Alt release commits an Alt+Tab session");

            hook.NotifyOpened();
            Key(NativeMethods.VK_MENU, NativeMethods.WM_SYSKEYDOWN);
            Key(NativeMethods.VK_MENU, NativeMethods.WM_SYSKEYUP);
            Require(commits == 1, "Alt release does not commit an alternate-shortcut session");
            Key(NativeMethods.VK_RETURN, NativeMethods.WM_KEYDOWN);
            Require(commits == 2, "Enter commits an alternate-shortcut session");
        }
        finally
        {
            Marshal.FreeHGlobal(data);
        }
    }

    private static SwitchTarget OnMonitor(
        SwitchTarget target, IntPtr monitor, bool onOtherDesktop = false, Guid desktopId = default) => new()
    {
        IsGroup = target.IsGroup,
        Windows = target.Windows.Select(w => new WindowInfo
        {
            Handle = w.Handle,
            Title = w.Title,
            ProcessName = w.ProcessName,
            ProcessId = w.ProcessId,
            Bounds = w.Bounds,
            MonitorHandle = monitor,
            ZOrder = w.ZOrder,
            IsMinimized = w.IsMinimized,
            IsMaximized = w.IsMaximized,
            IsOnOtherDesktop = onOtherDesktop,
            DesktopId = desktopId,
        }).ToList(),
    };

    private static T OverlayField<T>(SwitcherOverlayForm overlay, string name) =>
        (T)typeof(SwitcherOverlayForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(overlay)!;

    private static SwitchTarget? SelectedTarget(SwitcherOverlayForm overlay) =>
        (SwitchTarget?)typeof(SwitcherOverlayForm).GetProperty("Selected", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(overlay);

    private static void SelectTarget(SwitcherOverlayForm overlay, SwitchTarget target)
    {
        for (var i = 0; i < 10 && SelectedTarget(overlay) != target; i++)
        {
            overlay.Step(false);
        }

        if (SelectedTarget(overlay) != target)
        {
            throw new InvalidOperationException("Could not select fixture target.");
        }
    }

    private static Rectangle[] PreviewCells(SwitcherOverlayForm overlay, int index) =>
        (Rectangle[])typeof(SwitcherOverlayForm).GetMethod("ThumbnailCells", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, new object[]
            {
                OverlayField<List<Rectangle>>(overlay, "_tileRects")[index],
                OverlayField<List<SwitchTarget>>(overlay, "_view")[index],
            })!;

    private static Point Center(Rectangle rectangle) => new(
        rectangle.Left + rectangle.Width / 2, rectangle.Top + rectangle.Height / 2);

    private static void SendMouse(SwitcherOverlayForm overlay, string method, Point point,
        MouseButtons button = MouseButtons.None) =>
        typeof(Control).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(overlay, new object[] { new MouseEventArgs(button, 1, point.X, point.Y, 0) });

    private sealed class SwitcherFixture : IDisposable
    {
        private readonly List<ProbeWindow> _windows = new();
        public List<SwitchTarget> Targets { get; } = new();
        public SwitcherOverlayForm Overlay { get; }

        public SwitcherFixture()
        {
            foreach (var count in new[] { 1, 1, 1, 3, 2, 5, 1 })
            {
                var windows = new List<WindowInfo>();
                for (var i = 0; i < count; i++)
                {
                    var probe = new ProbeWindow(visible: false, toolWindow: false);
                    _windows.Add(probe);
                    windows.Add(new WindowInfo
                    {
                        Handle = probe.Handle,
                        Title = $"Target {Targets.Count} member {i}",
                        ProcessName = "SwitcherTest",
                        ProcessId = (uint)Environment.ProcessId,
                        Bounds = new Rectangle(0, 0, 500, 400),
                        MonitorHandle = IntPtr.Zero,
                        ZOrder = _windows.Count,
                        IsMinimized = false,
                        IsMaximized = false,
                    });
                }

                Targets.Add(new SwitchTarget { IsGroup = count > 1, Windows = windows });
            }

            Overlay = new SwitcherOverlayForm(Targets);
        }

        public void Dispose()
        {
            Overlay.Dispose();
            foreach (var window in _windows)
            {
                window.Dispose();
            }
        }
    }
}
