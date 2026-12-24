using System;
using System.Runtime.InteropServices;

namespace TinyViewer;

internal static class WindowChromeHelper
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left, Right, Top, Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    private static int Set(IntPtr hwnd, int attribute, int value)
    {
        try { return DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int)); }
        catch (DllNotFoundException) { return -1; }
        catch (EntryPointNotFoundException) { return -1; }
    }

    internal static void ApplyTitleBar(IntPtr hwnd)
    {
        if (Set(hwnd, 20, 1) < 0) Set(hwnd, 19, 1);
        Set(hwnd, 35, 0x26201D); // COLORREF
    }

    internal static void ApplyFramelessRoundCorner(IntPtr hwnd)
    {
        ApplyTitleBar(hwnd);
        if (Set(hwnd, 33, 2) < 0) return; // DWMWCP_ROUND
        // Request a system shadow even when WindowStyle.None removes the frame.
        var margins = new Margins { Left = 1, Right = 1, Top = 1, Bottom = 1 };
        try { DwmExtendFrameIntoClientArea(hwnd, ref margins); }
        catch (EntryPointNotFoundException) { }
        Set(hwnd, 34, 0x5C5048);
    }
}
