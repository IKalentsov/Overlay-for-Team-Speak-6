using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using OverlayForTS6.Core.Config;

namespace OverlayForTS6.App.Overlay;

/// <summary>
/// Окно оверлея (ARCHITECTURE §7). Живёт только пока есть данные; тема применяется из конфига,
/// строки — из снимка. Клик-сквозь включается в <see cref="OnSourceInitialized"/>.
/// </summary>
public partial class OverlayWindow : Window
{
    private static readonly TimeSpan MoveModeDuration = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan OpacityTransition = TimeSpan.FromMilliseconds(120);
    private const double IconGap = 6;

    private readonly ObservableCollection<RowViewModel> _rows = [];

    private DispatcherTimer? _moveTimer;
    private OverlayOptions? _theme;
    private bool _moveMode;
    private bool _dragging;
    private Point _dragOrigin;
    private double _leftStart;
    private double _topStart;

    public OverlayWindow()
    {
        InitializeComponent();
        RowsControl.ItemsSource = _rows;

        MouseLeftButtonDown += OnMoveMouseDown;
        MouseMove += OnMoveMouseMove;
        MouseLeftButtonUp += OnMoveMouseUp;
        LostMouseCapture += OnLostMouseCapture;
        Closed += (_, _) => TearDown();
    }

    /// <summary>Новая позиция после перетаскивания — для записи в overlay.json.</summary>
    public event EventHandler<Point>? Moved;

    /// <summary>Идёт перетаскивание: окно нельзя закрывать из-под мыши (§17).</summary>
    public bool IsDragging => _dragging;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowInterop.MakeClickThrough(this);
    }

    public void ApplyTheme(OverlayOptions options)
    {
        if (_theme == options)
        {
            return;
        }

        _theme = _moveMode ? null : options;
        // ширина окна — по самому длинному нику, но не больше width из конфига (§8)
        MaxWidth = options.Width;
        if (!_moveMode)
        {
            Left = options.X;
            Top = options.Y;
        }

        Resources["RowBackground"] = ParseBrush(options.Background);
        Resources["RowCornerRadius"] = new CornerRadius(options.CornerRadius);
        Resources["RowPadding"] = new Thickness(options.Padding, 0, options.Padding, 0);
        Resources["RowMargin"] = new Thickness(0, 0, 0, options.RowGap);
        Resources["IconMargin"] = new Thickness(IconGap, 0, 0, 0);
        Resources["RowTextMaxWidth"] = Math.Max(
            0,
            options.Width - (2 * options.Padding) - options.FontSize - IconGap);

        RowsControl.FontFamily = new FontFamily(options.FontFamily);
        RowsControl.FontSize = options.FontSize;
    }

    public void SetRows(IReadOnlyList<RowViewModel> rows)
    {
        if (SameRows(rows))
        {
            return;
        }

        // in-place: коллекция не пересоздаётся, строки без изменений сохраняют свои контейнеры (ARCHITECTURE §17)
        var wanted = rows.ToHashSet(ReferenceEqualityComparer.Instance);
        for (var i = _rows.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(_rows[i]))
            {
                _rows[i].PropertyChanged -= OnRowPropertyChanged;
                _rows.RemoveAt(i);
            }
        }

        for (var i = 0; i < rows.Count; i++)
        {
            if (i < _rows.Count && ReferenceEquals(_rows[i], rows[i]))
            {
                continue;
            }

            var existing = _rows.IndexOf(rows[i]);
            if (existing >= 0)
            {
                _rows.Move(existing, i);
            }
            else
            {
                rows[i].PropertyChanged += OnRowPropertyChanged;
                _rows.Insert(i, rows[i]);
            }
        }
    }

    private bool SameRows(IReadOnlyList<RowViewModel> rows)
    {
        if (_rows.Count != rows.Count)
        {
            return false;
        }

        for (var i = 0; i < rows.Count; i++)
        {
            if (!ReferenceEquals(_rows[i], rows[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Плавная смена прозрачности строки: молчащий ↔ говорящий за 120 мс (ARCHITECTURE §8).</summary>
    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(RowViewModel.Opacity) || sender is not RowViewModel row)
        {
            return;
        }

        if (RowsControl.ItemContainerGenerator.ContainerFromItem(row) is not ContentPresenter container)
        {
            return;
        }

        if (container.ContentTemplate?.FindName("RowContent", container) is not FrameworkElement content)
        {
            return;
        }

        content.BeginAnimation(
            OpacityProperty,
            new DoubleAnimation
            {
                To = row.Opacity,
                Duration = OpacityTransition,
                FillBehavior = FillBehavior.HoldEnd,
            });
    }

    /// <summary>
    /// Включает режим перемещения: окно перестаёт быть click-through и ловит мышь.
    /// Перетаскивание заканчивается отпусканием кнопки; если не начали — через 10 секунд.
    /// </summary>
    public bool BeginMoveMode()
    {
        if (!IsVisible || _moveMode)
        {
            return false;
        }

        _moveMode = true;
        WindowInterop.SetClickThrough(this, enabled: false);
        Cursor = Cursors.SizeAll;

        _moveTimer = new DispatcherTimer { Interval = MoveModeDuration };
        _moveTimer.Tick += OnMoveTimeout;
        _moveTimer.Start();
        return true;
    }

    public void CancelMoveMode() => EndMoveMode(save: false);

    public void ShowOverlay()
    {
        if (!IsVisible)
        {
            Show();
        }
    }

    public void HideOverlay()
    {
        CancelMoveMode();
        if (IsVisible)
        {
            Hide();
        }
    }

    private void OnMoveTimeout(object? sender, EventArgs e)
    {
        if (_dragging)
        {
            // не выдёргиваем окно из-под мыши; дадим закончить перетаскивание
            _moveTimer?.Start();
            return;
        }

        EndMoveMode(save: false);
    }

    private void OnMoveMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_moveMode)
        {
            return;
        }

        _dragging = true;
        _dragOrigin = ToScreenDip(e.GetPosition(this));
        _leftStart = Left;
        _topStart = Top;
        if (!CaptureMouse())
        {
            _dragging = false;
            return;
        }

        e.Handled = true;
    }

    private void OnMoveMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        var current = ToScreenDip(e.GetPosition(this));
        Left = _leftStart + (current.X - _dragOrigin.X);
        Top = _topStart + (current.Y - _dragOrigin.Y);
        e.Handled = true;
    }

    private void OnMoveMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        ReleaseMouseCapture();
        EndMoveMode(save: true);
        e.Handled = true;
    }

    private void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        EndMoveMode(save: false);
    }

    /// <summary>После Closed окно больше не используется: снимаем таймер, мышь и подписки строк.</summary>
    private void TearDown()
    {
        CancelMoveMode();

        foreach (var row in _rows)
        {
            row.PropertyChanged -= OnRowPropertyChanged;
        }

        _rows.Clear();
    }

    private void EndMoveMode(bool save)
    {
        if (!_moveMode)
        {
            return;
        }

        _moveMode = false;
        // После отмены перетаскивания восстановим позицию из конфига при обновлении строк.
        _theme = null;
        _moveTimer?.Stop();
        _moveTimer = null;
        Cursor = Cursors.Arrow;
        WindowInterop.SetClickThrough(this, enabled: true);

        if (save)
        {
            Moved?.Invoke(this, new Point(Math.Round(Left), Math.Round(Top)));
        }
    }

    private Point ToScreenDip(Point pointInWindow)
    {
        var screen = PointToScreen(pointInWindow);
        var dpi = VisualTreeHelper.GetDpi(this);
        return new Point(screen.X / dpi.DpiScaleX, screen.Y / dpi.DpiScaleY);
    }

    private static Brush ParseBrush(string text)
    {
        try
        {
            return new BrushConverter().ConvertFromString(text) as Brush ?? Brushes.Transparent;
        }
        catch (FormatException)
        {
            return Brushes.Transparent;
        }
    }
}
