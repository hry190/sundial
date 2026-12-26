using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace TimeRail;

/// <summary>
/// 让窗口标题栏融入程序深色主题：
/// - Win10 1809+：DWMWA_USE_IMMERSIVE_DARK_MODE → 深色标题栏
/// - Win11：DWMWA_CAPTION_COLOR / DWMWA_TEXT_COLOR → 精确设置底色与文字色
/// 旧系统上属性会被忽略，安全降级。
/// </summary>
internal static class DarkTitle
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModePre20H1 = 19;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;

    private static readonly uint CaptionColorRef = ColorRef(0x0E, 0x14, 0x1B); // #0E141B
    private static readonly uint TextColorRef = ColorRef(0xFF, 0xFF, 0xFF);

    public static void Enable(Window window)
    {
        window.SourceInitialized += (_, _) => Apply(window);
    }

    private static void Apply(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        TrySet(hwnd, DwmwaUseImmersiveDarkMode, 1);
        TrySet(hwnd, DwmwaUseImmersiveDarkModePre20H1, 1);
        TrySet(hwnd, DwmwaCaptionColor, CaptionColorRef);
        TrySet(hwnd, DwmwaTextColor, TextColorRef);
    }

    private static uint ColorRef(byte r, byte g, byte b) =>
        (uint)(r | (g << 8) | (b << 16)); // COLORREF 为 0x00BBGGRR

    private static void TrySet(IntPtr hwnd, int attribute, int value)
    {
        try
        {
            DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));
        }
        catch
        {
            // 旧系统不支持该属性，忽略
        }
    }

    private static void TrySet(IntPtr hwnd, int attribute, uint value)
    {
        try
        {
            DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(uint));
        }
        catch
        {
            // 旧系统不支持该属性，忽略
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref uint value, int size);
}
