using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using OverlayForTS6.Core.Config;
using static OverlayForTS6.App.Shell.Native;

namespace OverlayForTS6.App.Overlay;

// DrawText рисует белым по чёрному. Яркость сохраняем как маску покрытия,
// потому что GDI не поддерживает альфу DIB при выводе текста.
internal sealed unsafe class Renderer : IDisposable
{
    private readonly nint _dc = CreateCompatibleDC(0);
    private nint _font, _originalFont, _bitmap, _originalBitmap;
    private uint* _bits;
    private Pair _size;
    private string? _family;
    private Metrics _metrics;
    private byte[] _mask = [];
    private uint[] _background = [];

    public Pair ContentSize => new(_size.X, _size.Y - _metrics.Gap);

    public void Layout(RowVisual[] rows, OverlayOptions options, int dpi)
    {
        var m = Metrics.Scale(options, dpi);
        if (_family != options.FontFamily || _metrics.Font != m.Font)
        {
            var font = CreateFont(-m.Font, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 4, 0, options.FontFamily);
            Replace(ref _font, ref _originalFont, font);
            _family = options.FontFamily;
        }
        _metrics = m;

        Span<int> widths = stackalloc int[rows.Length];
        int width = 1;
        for (int i = 0; i < rows.Length; i++)
        {
            var client = rows[i].Client;
            GetTextExtentPoint32(_dc, client.Nickname, client.Nickname.Length, out var extent);
            widths[i] = m.RowWidth(extent.X, client.InputMuted);
            width = Math.Max(width, widths[i]);
        }
        Resize(new(width, (m.Height + m.Gap) * rows.Length));
        var pixels = new Span<uint>(_bits, _size.X * _size.Y);
        pixels.Clear();
        Array.Clear(_background, 0, pixels.Length);
        SetTextColor(_dc, 0xffffff);
        SetBkMode(_dc, 1);
        uint color = uint.Parse(options.Background.AsSpan(1), NumberStyles.HexNumber);
        if (options.Background.Length == 7) color |= 0xff000000;
        for (int i = 0; i < rows.Length; i++)
        {
            int top = i * (m.Height + m.Gap);
            var rect = new Rect { Left = m.Padding, Top = top, Right = Math.Min(width, m.Padding + m.TextLimit), Bottom = top + m.Height };
            const int flags = 0x4 | 0x20 | 0x800 | 0x8000; // VCENTER | SINGLELINE | NOPREFIX | END_ELLIPSIS
            if (rect.Right > rect.Left) DrawText(_dc, rows[i].Client.Nickname, -1, ref rect, flags);
            Plate(top, widths[i], color);
        }
        GdiFlush();
        for (int i = 0; i < pixels.Length; i++) _mask[i] = (byte)pixels[i];
        for (int i = 0; i < rows.Length; i++)
            if (rows[i].Client.InputMuted)
                Microphone(i * (m.Height + m.Gap), widths[i] - m.Padding - m.Font, rows[i].Client.MutedSpeech);
    }

    private void Replace(ref nint current, ref nint original, nint next)
    {
        if (next == 0) throw new Win32Exception();
        var previous = SelectObject(_dc, next);
        if (previous == 0)
        {
            DeleteObject(next);
            throw new Win32Exception();
        }
        if (current == 0) original = previous;
        else DeleteObject(current);
        current = next;
    }

    private void Resize(Pair size)
    {
        if (size == _size) return;
        var header = new BitmapHeader { Size = 40, Width = size.X, Height = -size.Y, Planes = 1, Bits = 32 };
        var bitmap = CreateDIBSection(_dc, ref header, 0, out var bits, 0, 0);
        Replace(ref _bitmap, ref _originalBitmap, bitmap);
        _bits = (uint*)bits;
        _size = size;
        int length = checked(size.X * size.Y);
        if (_mask.Length < length)
        {
            _mask = new byte[length];
            _background = new uint[length];
        }
    }

    private void Plate(int top, int width, uint color)
    {
        int height = _metrics.Height;
        double radius = Math.Min(_metrics.Radius, Math.Min(width, height) / 2.0);
        for (int y = 0; y < height; y++)
        {
            double dy = Math.Max(0, radius - Math.Min(y, height - 1 - y) - .5);
            for (int x = 0; x < width; x++)
            {
                double dx = Math.Max(0, radius - Math.Min(x, width - 1 - x) - .5);
                double coverage = dx * dy == 0 ? 1 : Math.Clamp(radius + .5 - Math.Sqrt(dx * dx + dy * dy), 0, 1);
                _background[(top + y) * _size.X + x] = Premultiply(color, coverage);
            }
        }
    }

    internal static uint Premultiply(uint color, double coverage)
    {
        uint a = (uint)Math.Round((color >> 24) * coverage);
        return (a << 24) | ((color >> 16 & 255) * a / 255 << 16) |
            ((color >> 8 & 255) * a / 255 << 8) | (color & 255) * a / 255;
    }

    // Расстояние до контура в исходной сетке 24×24. Сглаживание на один физический пиксель.
    private void Microphone(int top, int left, bool warning)
    {
        int size = _metrics.Font;
        double scale = size / 24.0;
        int offset = (_metrics.Height - size) / 2;
        for (int j = 0; j < size; j++)
        for (int i = 0; i < size; i++)
        {
            if (left + i < 0 || left + i >= _size.X || offset + j < 0 || offset + j >= _metrics.Height) continue;
            double x = (i + .5) / scale - 12, y = (j + .5) / scale;
            double capsule = Math.Abs(double.Hypot(x, y - Math.Clamp(y, 6.5, 10.5)) - 3);
            double arc = y >= 10.5 ? Math.Abs(double.Hypot(x, y - 10.5) - 5.5) : 100;
            double stem = double.Hypot(x, y - Math.Clamp(y, 16, 19.5));
            double foot = double.Hypot(x - Math.Clamp(x, -3, 3), y - 19.5);
            double t = Math.Clamp((x * 8 + (y - 12) * 9) / 145, -1, 1);
            double slash = double.Hypot(x - 8 * t, y - 12 - 9 * t) - .2;
            double distance = Math.Min(slash, Math.Min(Math.Min(capsule, arc), Math.Min(stem, foot)));
            int index = (top + offset + j) * _size.X + left + i;
            byte coverage = (byte)(255 * Math.Clamp(.5 + (1 - distance) * scale, 0, 1));
            // Красный значок остаётся ярким независимо от затухания ника.
            if (warning) _background[index] = ForegroundOver(_background[index], coverage, red: true);
            _mask[index] = warning ? (byte)0 : coverage;
        }
    }

    internal static uint WhiteOver(uint background, uint alpha) => ForegroundOver(background, alpha, red: false);

    private static uint ForegroundOver(uint background, uint alpha, bool red)
    {
        if (alpha == 0) return background;
        uint inverse = 255 - alpha;
        uint greenBlue = red ? 0 : alpha;
        return ((alpha + (background >> 24) * inverse / 255) << 24) |
            ((alpha + (background >> 16 & 255) * inverse / 255) << 16) |
            ((greenBlue + (background >> 8 & 255) * inverse / 255) << 8) |
            (greenBlue + (background & 255) * inverse / 255);
    }

    internal ReadOnlySpan<uint> Compose(RowVisual[] rows, long now)
    {
        int stride = _size.X * (_metrics.Height + _metrics.Gap);
        for (int row = 0; row < rows.Length; row++)
        {
            uint opacity = (uint)Math.Round(rows[row].Opacity(now) * 255);
            for (int i = row * stride; i < (row + 1) * stride; i++)
                _bits[i] = WhiteOver(_background[i], _mask[i] * opacity / 255);
        }
        return new ReadOnlySpan<uint>(_bits, _size.X * _size.Y);
    }

    public void Draw(nint hwnd, Pair position, RowVisual[] rows, long now)
    {
        Compose(rows, now);
        Pair origin = default;
        uint blend = 0x01ff0000; // AC_SRC_OVER, SourceConstantAlpha=255, AC_SRC_ALPHA
        if (!UpdateLayeredWindow(hwnd, 0, ref position, ref _size, _dc, ref origin, 0, ref blend, 2))
            throw new Win32Exception();
    }

    public void Dispose()
    {
        if (_font != 0) { SelectObject(_dc, _originalFont); DeleteObject(_font); }
        if (_bitmap != 0) { SelectObject(_dc, _originalBitmap); DeleteObject(_bitmap); }
        DeleteDC(_dc);
    }

    [StructLayout(LayoutKind.Sequential, Size = 40)]
    private struct BitmapHeader
    {
        public int Size, Width, Height;
        public ushort Planes, Bits;
    }

    [DllImport("gdi32")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] private static extern bool DeleteObject(nint handle);
    [DllImport("gdi32")] private static extern nint SelectObject(nint dc, nint handle);
    [DllImport("gdi32", SetLastError = true)] private static extern nint CreateDIBSection(nint dc, ref BitmapHeader header, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateFont(int height, int width, int angle, int orientation, int weight, uint italic, uint underline, uint strike, uint charset, uint precision, uint clip, uint quality, uint family, string name);
    [DllImport("gdi32", CharSet = CharSet.Unicode)] private static extern bool GetTextExtentPoint32(nint dc, string text, int length, out Pair size);
    [DllImport("gdi32")] private static extern uint SetTextColor(nint dc, uint color);
    [DllImport("gdi32")] private static extern int SetBkMode(nint dc, int mode);
    [DllImport("gdi32")] private static extern bool GdiFlush();
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int DrawText(nint dc, string text, int length, ref Rect rect, int flags);
    [DllImport("user32", SetLastError = true)] private static extern bool UpdateLayeredWindow(nint hwnd, nint target, ref Pair point, ref Pair size, nint dc, ref Pair origin, uint key, ref uint blend, uint flags);
}
