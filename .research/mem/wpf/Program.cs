using System.Windows;
using System.Windows.Media;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var app = new Application();
        var w = new Window
        {
            Width = 320,
            Height = 240,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Topmost = true,
            ShowInTaskbar = false,
            Left = 40,
            Top = 40
        };
        w.Show();
        app.Run();
    }
}
