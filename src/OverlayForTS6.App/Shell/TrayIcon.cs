using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using OverlayForTS6.Core.Logging;

namespace OverlayForTS6.App.Shell;

/// <summary>
/// Иконка в трее и меню (ARCHITECTURE §10). Точка в меню — цветная, когда данные идут,
/// серая, когда связи нет; причина — в тултипе (§11).
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const int MaxTextLength = 120;

    private readonly NotifyIcon _icon;
    private readonly Icon _liveIcon;
    private readonly Icon _idleIcon;
    private ToolStripMenuItem? _loggingItem;

    public TrayIcon(ILog log)
    {
        _liveIcon = CreateDot(Color.FromArgb(0x53, 0xC1, 0x6A));
        _idleIcon = CreateDot(Color.FromArgb(0x92, 0x92, 0x92));

        _icon = new NotifyIcon
        {
            Icon = _idleIcon,
            Text = "Overlay for TeamSpeak 6",
            Visible = true,
            ContextMenuStrip = BuildMenu(),
        };
        _icon.MouseClick += OnIconMouseClick;

        log.Debug("tray icon created");
    }

    /// <summary>Левый клик по иконке тоже открывает меню — иначе пункт «Запись логов» трудно найти.</summary>
    private void OnIconMouseClick(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            _icon.ContextMenuStrip?.Show(Cursor.Position);
        }
    }

    public event EventHandler? CheckConnectionClicked;

    public event EventHandler? MoveOverlayClicked;

    public event EventHandler? ToggleVisibleClicked;

    public event EventHandler? OpenConfigClicked;

    public event EventHandler? OpenLogClicked;

    public event EventHandler? ToggleLoggingClicked;

    public event EventHandler? ExitClicked;

    public void SetStatus(string status, bool live)
    {
        _icon.Icon = live ? _liveIcon : _idleIcon;
        var text = $"Overlay for TS6 — {status}";
        _icon.Text = text.Length <= MaxTextLength ? text : text[..MaxTextLength];
    }

    /// <summary>Подсказка пользователю (режим перемещения и т.п.).</summary>
    public void ShowMessage(string title, string text)
    {
        _icon.BalloonTipTitle = title;
        _icon.BalloonTipText = text;
        _icon.BalloonTipIcon = ToolTipIcon.Info;
        _icon.ShowBalloonTip(3000);
    }

    /// <summary>Пункт меню показывает текущее состояние записи логов и переключается по клику.</summary>
    public void SetLoggingEnabled(bool enabled)
    {
        if (_loggingItem is null)
        {
            return;
        }

        _loggingItem.Checked = enabled;
        _loggingItem.Text = enabled ? "Запись логов: включена" : "Запись логов: выключена";
    }

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(Item("Проверить подключение", () => CheckConnectionClicked?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(Item("Переместить оверлей", () => MoveOverlayClicked?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(Item("Показать/скрыть оверлей", () => ToggleVisibleClicked?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Открыть конфиг", () => OpenConfigClicked?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(Item("Открыть лог", () => OpenLogClicked?.Invoke(this, EventArgs.Empty)));
        _loggingItem = new ToolStripMenuItem(
            "Запись логов: выключена",
            null,
            (_, _) => ToggleLoggingClicked?.Invoke(this, EventArgs.Empty));
        menu.Items.Add(_loggingItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Выход", () => ExitClicked?.Invoke(this, EventArgs.Empty)));
        return menu;
    }

    private static ToolStripMenuItem Item(string text, Action action) =>
        new(text, null, (_, _) => action());

    private static Icon CreateDot(Color color)
    {
        using var bitmap = new Bitmap(16, 16);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(Color.Transparent);
            using var brush = new SolidBrush(color);
            graphics.FillEllipse(brush, 2, 2, 12, 12);
        }

        var handle = bitmap.GetHicon();
        try
        {
            using var icon = Icon.FromHandle(handle);
            return (Icon)icon.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose();
        _liveIcon.Dispose();
        _idleIcon.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);
}
