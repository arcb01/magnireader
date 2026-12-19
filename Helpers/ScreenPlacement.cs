using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace MagniReader.Helpers;

/// <summary>
/// Places MagniReader's on-screen windows (reading overlay, hover box, playback strip)
/// directly in physical screen pixels, the same space UI Automation, OCR and the mouse
/// hook give their positions in.
/// </summary>
/// <remarks>
/// These windows used to be placed through WPF's Left/Top/Width/Height (DIPs), with
/// <see cref="SystemParameters"/>' virtual screen size and a DPI scale read once. That
/// mixes three DPIs that only agree until the displays change: SystemParameters stay at
/// the DPI the app started with, a window's Left/Top are converted with the DPI of the
/// monitor it is on now, and a cached scale is whatever it was when it was read. After
/// a monitor sleeps/wakes, a dock or RDP connection, or a change of scaling, Windows
/// moves the windows to another monitor and they keep the wrong scale, so the boxes are
/// drawn off by a growing amount until the app is restarted.
/// Everything here is read live from Win32 on every call, so nothing can go stale.
/// </remarks>
public static class ScreenPlacement
{
    /// <summary>The whole virtual screen (all monitors), in physical pixels, read now.</summary>
    public static Int32Rect VirtualScreenPx() => new(
        NativeInterop.GetSystemMetrics(NativeInterop.SM_XVIRTUALSCREEN),
        NativeInterop.GetSystemMetrics(NativeInterop.SM_YVIRTUALSCREEN),
        NativeInterop.GetSystemMetrics(NativeInterop.SM_CXVIRTUALSCREEN),
        NativeInterop.GetSystemMetrics(NativeInterop.SM_CYVIRTUALSCREEN));

    /// <summary>
    /// Scale (1.0 = 96 DPI, 1.5 = 144 DPI…) of the monitor that holds the given
    /// physical point, or the nearest one.
    /// </summary>
    public static double MonitorScaleAt(double x, double y)
    {
        try
        {
            var pt = new POINT { X = (int)Math.Round(x), Y = (int)Math.Round(y) };
            var monitor = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero &&
                GetDpiForMonitor(monitor, MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX > 0)
                return dpiX / 96.0;
        }
        catch (Exception) { /* shcore missing (Windows 7): fall through */ }
        return 1.0;
    }

    /// <summary>The DPI scale WPF is rendering this window's content with right now.</summary>
    public static DpiScale CurrentDpi(Visual window)
    {
        try { return VisualTreeHelper.GetDpi(window); }
        catch (Exception) { return new DpiScale(1.0, 1.0); }
    }

    /// <summary>
    /// Moves (and optionally resizes) a window to a physical-pixel rect.
    /// When the move takes the window onto a monitor with another DPI, WPF reacts to the
    /// DPI change by resizing/moving the window itself, so the placement is checked and
    /// applied again until it holds.
    /// </summary>
    /// <returns>The window's rect in physical pixels after placing it.</returns>
    public static Int32Rect Place(IntPtr hwnd, int x, int y, int width, int height, bool resize = true)
    {
        if (hwnd == IntPtr.Zero) return new Int32Rect(x, y, width, height);

        uint flags = NativeInterop.SWP_NOZORDER | NativeInterop.SWP_NOACTIVATE;
        if (!resize) flags |= NativeInterop.SWP_NOSIZE;

        NativeInterop.RECT r = default;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            NativeInterop.SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height, flags);
            if (!NativeInterop.GetWindowRect(hwnd, out r)) break;
            bool placed = r.Left == x && r.Top == y &&
                          (!resize || (r.Right - r.Left == width && r.Bottom - r.Top == height));
            if (placed) break;
        }
        return new Int32Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    // ─── Win32 ─────────────────────────────────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int MDT_EFFECTIVE_DPI = 0;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
}
