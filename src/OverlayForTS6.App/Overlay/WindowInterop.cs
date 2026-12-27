using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace OverlayForTS6.App.Overlay;

/// <summary>Расширенные стили окна через Win32 (ARCHITECTURE §7).</summary>
internal static class WindowInterop
{
    private const int GwlExStyle = -20;

    private const nint WsExTransparent = 0x00000020;
    private const nint WsExNoActivate = 0x08000000;
    private const nint WsExToolWindow = 0x00000080;

    /// <summary>Клики проходят сквозь окно, фокус окно не забирает, в Alt+Tab его нет.</summary>
    public static void MakeClickThrough(Window window) => SetClickThrough(window, enabled: true);

    /// <summary>
    /// Режим перемещения: на время снимаем click-through/no-activate, чтобы окно принимало мышь,
    /// затем возвращаем. ToolWindow остаётся всегда.
    /// </summary>
    public static void SetClickThrough(Window window, bool enabled)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0)
        {
            return;
        }

        var style = GetWindowLongPtr(handle, GwlExStyle);
        style &= ~(WsExTransparent | WsExNoActivate);
        style |= WsExToolWindow;
        if (enabled)
        {
            style |= WsExTransparent | WsExNoActivate;
        }

        SetWindowLongPtr(handle, GwlExStyle, style);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);
}
