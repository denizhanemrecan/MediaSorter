using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;

namespace MediaSorter.App;

[SupportedOSPlatform("windows")]
internal static class WindowsTitleBar
{
    private const int DwmCaptionColor = 35;
    private const int SurfaceColor = 0x00201C1A;

    public static void UseSurfaceColor(Window window)
    {
        if (window.TryGetPlatformHandle() is not { } handle)
            return;
        int color = SurfaceColor;
        _ = DwmSetWindowAttribute(handle.Handle, DwmCaptionColor, ref color, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
