using System.Runtime.InteropServices;
using AltTabPlus.Diagnostics;
using AltTabPlus.Native;

namespace AltTabPlus.Windows;

internal static class VirtualDesktop
{
    public static readonly Guid UnknownOther = new("ffffffff-ffff-ffff-ffff-ffffffffffff");

    private static readonly IVirtualDesktopManager? Manager = Create();

    public static bool? IsOnCurrentDesktop(IntPtr hwnd)
    {
        if (Manager is null || hwnd == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var hr = Manager.IsWindowOnCurrentVirtualDesktop(hwnd, out var onCurrent);
            if (hr == 0)
            {
                return onCurrent != 0;
            }

            Log.Write($"VirtualDesktop: IsWindowOnCurrentVirtualDesktop hwnd=0x{hwnd:X} hr=0x{hr:X8}; using DWM cloak fallback");
        }
        catch (COMException ex)
        {
            Log.Write($"VirtualDesktop: IsWindowOnCurrentVirtualDesktop hwnd=0x{hwnd:X} failed: {ex.Message}; using DWM cloak fallback");
        }

        return null;
    }

    public static Guid GetId(IntPtr hwnd)
    {
        if (Manager is null || hwnd == IntPtr.Zero)
        {
            return Guid.Empty;
        }

        try
        {
            var hr = Manager.GetWindowDesktopId(hwnd, out var id);
            if (hr == 0)
            {
                return id;
            }

            Log.Write($"VirtualDesktop: GetWindowDesktopId hwnd=0x{hwnd:X} hr=0x{hr:X8}");
        }
        catch (COMException ex)
        {
            Log.Write($"VirtualDesktop: GetWindowDesktopId hwnd=0x{hwnd:X} failed: {ex.Message}");
        }

        return Guid.Empty;
    }

    public static bool IsCloaked(IntPtr hwnd, out int flags)
    {
        flags = 0;
        return NativeMethods.DwmGetWindowAttribute(
                hwnd, NativeMethods.DWMWA_CLOAKED, out flags, sizeof(int)) == 0
            && flags != 0;
    }

    public static Guid Bucket(Guid desktopId, bool onOtherDesktop)
    {
        // Current windows, including pinned windows, share one grouping bucket.
        if (!onOtherDesktop)
        {
            return Guid.Empty;
        }

        if (desktopId != Guid.Empty)
        {
            return desktopId;
        }

        return UnknownOther;
    }

    private static IVirtualDesktopManager? Create()
    {
        try
        {
            return (IVirtualDesktopManager)new CVirtualDesktopManager();
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            Log.Write($"VirtualDesktop: manager unavailable: {ex.Message}; using DWM cloak fallback");
            return null;
        }
    }

    [ComImport]
    [Guid("aa509086-5ca9-4c25-8f95-589d3c07b48a")]
    private class CVirtualDesktopManager
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b")]
    private interface IVirtualDesktopManager
    {
        [PreserveSig]
        int IsWindowOnCurrentVirtualDesktop(IntPtr topLevelWindow, out int onCurrentDesktop);

        [PreserveSig]
        int GetWindowDesktopId(IntPtr topLevelWindow, out Guid desktopId);

        [PreserveSig]
        int MoveWindowToDesktop(IntPtr topLevelWindow, ref Guid desktopId);
    }
}
