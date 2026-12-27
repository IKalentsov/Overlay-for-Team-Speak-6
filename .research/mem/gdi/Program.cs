using System.Diagnostics;
using System.Runtime.InteropServices;

internal static unsafe class Program
{
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int SW_SHOWNOACTIVATE = 4;
    private const uint WM_TIMER = 0x0113;
    private const uint WM_DESTROY = 0x0002;
    private const uint ULW_ALPHA = 0x00000002;
    private const int W = 320;
    private const int H = 260;
    private const int Rows = 20;

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize; public uint style; public IntPtr lpfnWndProc;
        public int cbClsExtra; public int cbWndExtra; public IntPtr hInstance;
        public IntPtr hIcon; public IntPtr hCursor; public IntPtr hbrBackground;
        public string? lpszMenuName; public string? lpszClassName; public IntPtr hIconSm;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO { public BITMAPINFOHEADER bmiHeader; public uint bmiColors; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; }

    private delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEX c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(int ex, string cls, string name, int style,
        int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst,
        ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, uint crKey,
        ref BLENDFUNCTION pblend, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr h, IntPtr id, uint ms, IntPtr proc);
    [DllImport("user32.dll")] private static extern int GetMessageW(out MSG m, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MSG m);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? n);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO bmi, uint usage,
        out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFontW(int h, int w, int esc, int orient, int weight,
        uint italic, uint underline, uint strike, uint charset, uint outPrec, uint clipPrec,
        uint quality, uint pitch, string face);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr hdc, uint color);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern bool TextOutW(IntPtr hdc, int x, int y, string s, int c);

    private static IntPtr _hwnd, _memDc, _dib, _oldBmp, _font;
    private static uint* _bits;
    private static WndProc? _wndProc;
    private static readonly Stopwatch FrameSw = new();
    private static double _frameMs;
    private static double _totalRenderMs;
    private static readonly Stopwatch _wall = Stopwatch.StartNew();
    private static int _frames;
    private static readonly string[] Names = new string[Rows];

    private static void Render()
    {
        FrameSw.Restart();
        // clear to fully transparent
        new Span<uint>(_bits, W * H).Clear();
        SetBkMode(_memDc, 1 /*TRANSPARENT*/);
        for (int i = 0; i < Rows; i++)
        {
            uint color = (i % 3 == 0) ? 0xFFFFFFFFu : 0xFFD8D8D8u;
            SetTextColor(_memDc, color);
            TextOutW(_memDc, 12, 8 + i * 12, Names[i], Names[i].Length);
        }
        // premultiplied alpha fix-up: A = max(R,G,B)
        for (int i = 0; i < W * H; i++)
        {
            uint p = _bits[i];
            uint r = p & 0xFF, g = (p >> 8) & 0xFF, b = (p >> 16) & 0xFF;
            uint a = Math.Max(r, Math.Max(g, b));
            _bits[i] = (a << 24) | (p & 0x00FFFFFF);
        }
        var dst = new POINT { X = 100, Y = 100 };
        var size = new SIZE { cx = W, cy = H };
        var src = new POINT { X = 0, Y = 0 };
        var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
        UpdateLayeredWindow(_hwnd, IntPtr.Zero, ref dst, ref size, _memDc, ref src, 0, ref blend, ULW_ALPHA);
        FrameSw.Stop();
        _frameMs += FrameSw.Elapsed.TotalMilliseconds;
        _totalRenderMs += FrameSw.Elapsed.TotalMilliseconds;
        if (++_frames % 300 == 0)
        {
            double wall = _wall.Elapsed.TotalSeconds;
            Console.WriteLine($"frames={_frames} wallSec={wall:F1} fps={_frames / wall:F1} " +
                $"avgRenderMs={_totalRenderMs / _frames:F3} busyPct={100 * _totalRenderMs / (wall * 1000):F2}");
            Console.Out.Flush();
        }
    }

    private static IntPtr WndProcImpl(IntPtr h, uint m, IntPtr w, IntPtr l)
    {
        if (m == WM_TIMER) { Render(); return IntPtr.Zero; }
        if (m == WM_DESTROY) { PostQuitMessage(0); return IntPtr.Zero; }
        return DefWindowProcW(h, m, w, l);
    }

    [STAThread]
    private static void Main(string[] args)
    {
        bool idle = args.Length > 0 && args[0] == "idle";
        for (int i = 0; i < Rows; i++) Names[i] = $"Player{i + 1:00}  speaking  [M]  [D]";

        var inst = GetModuleHandleW(null);
        _wndProc = WndProcImpl;
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = inst,
            lpszClassName = "LayeredOverlayTest"
        };
        RegisterClassExW(ref wc);
        _hwnd = CreateWindowExW(
            WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST,
            "LayeredOverlayTest", "ov", WS_POPUP, 100, 100, W, H,
            IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);

        _memDc = CreateCompatibleDC(IntPtr.Zero);
        var bmi = new BITMAPINFO();
        bmi.bmiHeader.biSize = (uint)sizeof(BITMAPINFOHEADER);
        bmi.bmiHeader.biWidth = W;
        bmi.bmiHeader.biHeight = -H;
        bmi.bmiHeader.biPlanes = 1;
        bmi.bmiHeader.biBitCount = 32;
        bmi.bmiHeader.biCompression = 0;
        _dib = CreateDIBSection(_memDc, ref bmi, 0, out var bits, IntPtr.Zero, 0);
        _bits = (uint*)bits;
        _oldBmp = SelectObject(_memDc, _dib);
        _font = CreateFontW(13, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 4 /*ANTIALIASED*/, 0, "Segoe UI");
        SelectObject(_memDc, _font);

        ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
        Render();
        Console.WriteLine($"{W}x{H} window created, mode={(idle ? "idle" : "30Hz")}");
        Console.Out.Flush();

        if (!idle) SetTimer(_hwnd, 1, 33, IntPtr.Zero);

        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }
}
