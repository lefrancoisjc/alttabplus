using System.Reflection;
using System.Text.Json;
using AltTabPlus.Native;
using AltTabPlus.Settings;
using AltTabPlus.UI;
using AltTabPlus.Windows;

namespace AltTabPlus.Tests;

internal static partial class Program
{
    [STAThread]
    private static void Main()
    {
        var settingsDirectory = Path.Combine(Path.GetTempPath(), "AltTabPlus-checks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(settingsDirectory);
        var realSettings = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AltTabPlus",
            "settings.json");
        var realSettingsBefore = File.Exists(realSettings) ? File.ReadAllText(realSettings) : null;
        AppSettings.FilePathOverride = Path.Combine(settingsDirectory, "settings.json");
        try
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            CheckBounds();
            CheckSettingsLayout();
            CheckRestoredBounds(FormWindowState.Normal);
            CheckRestoredBounds(FormWindowState.Minimized);
            CheckWindowEnumeration();
            CheckRealMonitorEnumeration();
            CheckSettingsCloseToTray();
            CheckSwitcherNavigation();
            CheckSwitcherClicks();
            CheckSwitcherHover();
            CheckMultiMonitorSwitcher();
            var realSettingsAfter = File.Exists(realSettings) ? File.ReadAllText(realSettings) : null;
            Require(realSettingsBefore == realSettingsAfter, "checks leave the real settings.json unchanged");
            Console.WriteLine("All regression checks passed.");
        }
        finally
        {
            AppSettings.FilePathOverride = null;
            try
            {
                Directory.Delete(settingsDirectory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static void CheckBounds()
    {
        var area = new Rectangle(-1920, 0, 1920, 1040);
        var minimum = new Size(496, 399);
        var normal = new Rectangle(-1800, 100, 800, 700);
        Require(SettingsForm.FitWindowBounds(normal, area, minimum) == normal, "preserve valid bounds");
        Require(SettingsForm.FitWindowBounds(new Rectangle(4000, -900, 6000, 3000), area, minimum) == area,
            "recover offscreen oversized bounds");
        var small = SettingsForm.FitWindowBounds(new Rectangle(-100, 1000, 20, 20), area, minimum);
        Require(small == new Rectangle(-496, 641, 496, 399), "enforce minimum and keep all edges onscreen");

        var settings = new AppSettings { SettingsWindowBounds = normal };
        var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        Require(JsonSerializer.Deserialize<AppSettings>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
        })?.SettingsWindowBounds == normal, "round-trip saved bounds");
        Require(JsonSerializer.Deserialize<AppSettings>("{}")?.SettingsWindowBounds is null,
            "load settings without saved bounds");
        Require(JsonSerializer.Deserialize<AppSettings>("{}")?.MultiMonitorSwitcher == false,
            "existing settings keep multi-monitor mode disabled");
        Require(JsonSerializer.Deserialize<AppSettings>("{}")?.ShowSettingsInSwitcher == false,
            "existing settings keep the settings window out of the switcher");
        Require(JsonSerializer.Deserialize<AppSettings>(
            JsonSerializer.Serialize(new AppSettings { MultiMonitorSwitcher = true }))?.MultiMonitorSwitcher == true,
            "multi-monitor option persists");
        Require(JsonSerializer.Deserialize<AppSettings>(
            JsonSerializer.Serialize(new AppSettings { ShowSettingsInSwitcher = true }))?.ShowSettingsInSwitcher == true,
            "settings-in-switcher option persists");
    }

    private static void CheckSettingsLayout()
    {
        using var form = new SettingsForm(new AppSettings(), SystemIcons.Application);
        Require(form.FormBorderStyle == FormBorderStyle.Sizable && form.MaximizeBox, "native resizable window");
        form.ClientSize = new Size(480, 360);
        LayoutTree(form);
        var content = form.Controls.OfType<TableLayoutPanel>().Single();
        var cards = content.Controls.OfType<Panel>().ToArray();
        Require(cards.Length == 5, "all settings sections present");
        var initialWidth = cards[0].Width;
        var ignored = Descendants(form).OfType<ListBox>().Single();
        var initialListWidth = ignored.Width;

        form.ClientSize = new Size(900, 1100);
        LayoutTree(form);
        Require(cards.All(c => c.Width > initialWidth), "all cards expand");
        Require(ignored.Width > initialListWidth, "ignored-app list expands");
        Require(cards.SelectMany(c => c.Controls.OfType<SettingsToggle>()).All(t => t.Width == t.Parent!.ClientSize.Width),
            "toggles fill cards");
        Require(cards.All(c => c.Controls.Cast<Control>().All(child =>
            child.Left >= 0 && child.Right <= c.ClientSize.Width && child.Top >= 0 && child.Bottom <= c.ClientSize.Height)),
            "no overflowing card controls at large size");

        form.ClientSize = new Size(480, 360);
        LayoutTree(form);
        Require(cards.All(c => c.Controls.Cast<Control>().All(child =>
            child.Left >= 0 && child.Right <= c.ClientSize.Width && child.Top >= 0 && child.Bottom <= c.ClientSize.Height)),
            "no overflowing card controls at minimum size");
        Require(content.Height > form.ClientSize.Height && form.VerticalScroll.Visible,
            "content remains vertically scrollable");
        Require(!form.HorizontalScroll.Visible && content.Width <= form.ClientSize.Width,
            "minimum width does not require horizontal scrolling");
    }

    private static void CheckRestoredBounds(FormWindowState state)
    {
        var area = Screen.PrimaryScreen!.WorkingArea;
        var saved = new Rectangle(area.Left + 20, area.Top + 20, 700, 600);
        var settings = new AppSettings { SettingsWindowBounds = saved };
        var form = new SettingsForm(settings, SystemIcons.Application);
        try
        {
            _ = form.Handle;
            form.WindowState = state;
            typeof(SettingsForm).GetMethod("OnLoad", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(form, new object[] { EventArgs.Empty });
            var actual = state == FormWindowState.Normal ? form.Bounds : form.RestoreBounds;
            Require(actual == SettingsForm.FitWindowBounds(saved, area, form.MinimumSize),
                $"restore saved bounds when initially {state}");
            Require(form.WindowState == state, $"preserve initial {state} state");
        }
        finally
        {
            // Do not write to the real user's settings during UI tests.
            settings.SettingsWindowBounds = form.WindowState == FormWindowState.Normal ? form.Bounds : form.RestoreBounds;
            form.Dispose();
        }
    }

    private static void CheckWindowEnumeration()
    {
        using var standard = new ProbeWindow(visible: true, toolWindow: false);
        using var hidden = new ProbeWindow(visible: false, toolWindow: false);
        using var tool = new ProbeWindow(visible: true, toolWindow: true);
        using var overlay = new SwitcherOverlayForm(new());
        overlay.Location = new Point(-20000, -20000);
        NativeMethods.ShowWindow(overlay.Handle, NativeMethods.SW_SHOWNOACTIVATE);
        Require(NativeMethods.IsWindowVisible(overlay.Handle), "overlay exclusion exercised while visible");
        var windows = WindowEnumerator.GetAltTabWindows();
        Require(windows.All(w => w.Handle != standard.Handle), "exclude own-process windows by default");
        Require(windows.All(w => w.Handle != hidden.Handle && w.Handle != tool.Handle),
            "exclude hidden and tool windows");
        var withSettings = WindowEnumerator.GetAltTabWindows(new WindowQuery
        {
            IncludeSettingsWindow = true,
            SettingsWindow = standard.Handle,
        });
        Require(withSettings.Any(w => w.Handle == standard.Handle),
            "include the settings window when that option is on");
        Require(withSettings.All(w => w.Handle != hidden.Handle && w.Handle != tool.Handle),
            "settings option still excludes hidden and tool windows");
        var allDesktops = WindowEnumerator.GetAltTabWindows(new WindowQuery { IncludeOtherDesktops = true });
        Require(allDesktops.All(w => w.Handle != hidden.Handle && w.Handle != tool.Handle),
            "exclude technical windows even with other desktops enabled");
        Require(windows.Concat(allDesktops).All(w => w.Handle != overlay.Handle),
            "never include the actual switcher overlay");
    }

    private static void CheckSettingsCloseToTray()
    {
        foreach (var showTaskbarButton in new[] { false, true })
        {
            var settings = new AppSettings { ShowTaskbarButton = showTaskbarButton };
            using var form = new SettingsForm(settings, SystemIcons.Application);
            try
            {
                form.ApplyTaskbarPresence();
                Require(form.Visible == showTaskbarButton,
                    $"preserve startup taskbar option {showTaskbarButton}");

                for (var cycle = 0; cycle < 2; cycle++)
                {
                    form.Reveal();
                    var handle = form.Handle;
                    Require(form.Visible && form.ShowInTaskbar
                        && NativeMethods.IsWindowVisible(handle)
                        && NativeMethods.GetWindow(handle, NativeMethods.GW_OWNER) == IntPtr.Zero
                        && (NativeMethods.GetWindowLong(handle, NativeMethods.GWL_EXSTYLE)
                            & NativeMethods.WS_EX_TOOLWINDOW) == 0,
                        $"revealed settings are a standard taskbar window (option {showTaskbarButton}, cycle {cycle})");
                    Require(WindowEnumerator.GetAltTabWindows(new WindowQuery { IncludeHidden = true })
                        .All(window => window.Handle != handle),
                        $"revealed settings stay out of the switcher by default (option {showTaskbarButton}, cycle {cycle})");
                    var included = WindowEnumerator.GetAltTabWindows(new WindowQuery
                    {
                        IncludeHidden = true,
                        IncludeSettingsWindow = true,
                        SettingsWindow = handle,
                    });
                    var ownWindows = WindowEnumerator.GetAltTabWindows(new WindowQuery
                    {
                        IncludeHidden = true,
                        IncludeOwnWindows = true,
                    });
                    var titleLength = NativeMethods.GetWindowTextLength(handle);
                    var onCurrent = VirtualDesktop.IsOnCurrentDesktop(handle);
                    var cloaked = VirtualDesktop.IsCloaked(handle, out var cloakFlags);
                    Require(included.Any(window => window.Handle == handle),
                        $"revealed settings appear when that option is on (option {showTaskbarButton}, cycle {cycle}); "
                        + $"ownWindows={ownWindows.Any(window => window.Handle == handle)} "
                        + $"titleLength={titleLength} iconic={NativeMethods.IsIconic(handle)} "
                        + $"onCurrent={onCurrent?.ToString() ?? "unknown"} cloaked={cloaked} cloak=0x{cloakFlags:X} "
                        + $"desktop={VirtualDesktop.GetId(handle):N}");

                    settings.SettingsWindowBounds = form.Bounds;
                    form.Close();
                    if (showTaskbarButton)
                    {
                        Require(!form.IsDisposed && form.Visible && form.WindowState == FormWindowState.Minimized,
                            $"closing minimizes settings while the taskbar button stays (cycle {cycle})");
                    }
                    else
                    {
                        Require(!form.IsDisposed && !form.Visible && !NativeMethods.IsWindowVisible(form.Handle),
                            $"closing hides settings without disposing them (cycle {cycle})");
                    }

                    Require(WindowEnumerator.GetAltTabWindows(new WindowQuery { IncludeHidden = true })
                        .All(window => window.Handle != form.Handle),
                        $"closed settings are absent from the switcher (option {showTaskbarButton}, cycle {cycle})");
                }
            }
            finally
            {
                settings.SettingsWindowBounds = form.WindowState == FormWindowState.Normal
                    ? form.Bounds : form.RestoreBounds;
            }
        }
    }

    private static void CheckRealMonitorEnumeration()
    {
        var screens = Screen.AllScreens;
        if (screens.Length < 2)
        {
            Console.WriteLine("SKIP: real multi-monitor enumeration requires two monitors");
            return;
        }

        static Point InWorkArea(Screen screen) => new(screen.WorkingArea.Left + 10, screen.WorkingArea.Top + 10);
        using var first = new ProbeWindow(true, false, InWorkArea(screens[0]), new Size(2, 2));
        using var second = new ProbeWindow(true, false, InWorkArea(screens[1]), new Size(2, 2));
        var firstMonitor = NativeMethods.MonitorFromWindow(first.Handle, NativeMethods.MONITOR_DEFAULTTONULL);
        var secondMonitor = NativeMethods.MonitorFromWindow(second.Handle, NativeMethods.MONITOR_DEFAULTTONULL);
        var all = WindowEnumerator.GetAltTabWindows(new WindowQuery { IncludeOwnWindows = true });
        var firstOnly = WindowEnumerator.GetAltTabWindows(new WindowQuery
        {
            CurrentMonitorOnly = true,
            Monitor = firstMonitor,
            IncludeOwnWindows = true,
        });
        Require(firstMonitor != IntPtr.Zero && secondMonitor != IntPtr.Zero && firstMonitor != secondMonitor
            && all.Any(w => w.Handle == first.Handle && w.MonitorHandle == firstMonitor)
            && all.Any(w => w.Handle == second.Handle && w.MonitorHandle == secondMonitor),
            "real windows are attributed to their physical monitors");
        Require(firstOnly.Any(w => w.Handle == first.Handle) && firstOnly.All(w => w.Handle != second.Handle),
            "current-monitor filter excludes windows on the other physical monitor");
    }

    private static void LayoutTree(Control parent)
    {
        parent.PerformLayout();
        foreach (Control child in parent.Controls)
        {
            LayoutTree(child);
        }
    }

    private static IEnumerable<Control> Descendants(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(child => new[] { child }.Concat(Descendants(child)));

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"FAIL: {message}");
        }

        Console.WriteLine($"PASS: {message}");
    }

    private sealed class ProbeWindow : NativeWindow, IDisposable
    {
        public ProbeWindow(bool visible, bool toolWindow, Point? location = null, Size? size = null)
        {
            var origin = location ?? new Point(-20000, -20000);
            var dimensions = size ?? new Size(500, 400);
            CreateHandle(new CreateParams
            {
                Caption = $"AltTabPlus regression {Guid.NewGuid():N}",
                X = origin.X,
                Y = origin.Y,
                Width = dimensions.Width,
                Height = dimensions.Height,
                Style = unchecked((int)0x80000000) | (visible ? 0x10000000 : 0),
                ExStyle = NativeMethods.WS_EX_NOACTIVATE | (toolWindow ? NativeMethods.WS_EX_TOOLWINDOW : 0),
            });
        }

        public void Dispose() => DestroyHandle();
    }
}
