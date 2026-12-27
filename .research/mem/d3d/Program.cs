using System.Diagnostics;
using System.Runtime.InteropServices;

internal static class Program
{
    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(
        IntPtr adapter, int driverType, IntPtr software, uint flags,
        IntPtr featureLevels, uint featureLevelsCount, uint sdkVersion,
        out IntPtr device, out int featureLevel, out IntPtr context);

    private static (double priv, double ws) Mem()
    {
        using var p = Process.GetCurrentProcess();
        p.Refresh();
        return (p.PrivateMemorySize64 / 1048576.0, p.WorkingSet64 / 1048576.0);
    }

    [STAThread]
    private static void Main()
    {
        var (p0, w0) = Mem();
        Console.WriteLine($"baseline private={p0:F1} MB ws={w0:F1} MB");

        int hr = D3D11CreateDevice(IntPtr.Zero, 1 /*HARDWARE*/, IntPtr.Zero, 0,
            IntPtr.Zero, 0, 7 /*D3D11_SDK_VERSION*/, out var dev, out var fl, out var ctx);
        Console.WriteLine($"hr=0x{hr:X8} featureLevel=0x{fl:X}");

        GC.Collect();
        GC.WaitForPendingFinalizers();
        Thread.Sleep(500);
        var (p1, w1) = Mem();
        Console.WriteLine($"after D3D11 device private={p1:F1} MB (+{p1 - p0:F1}) ws={w1:F1} MB (+{w1 - w0:F1})");
        Console.WriteLine("ready");
        Thread.Sleep(Timeout.Infinite);
    }
}
