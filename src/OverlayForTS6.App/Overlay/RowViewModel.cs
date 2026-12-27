using System.ComponentModel;
using OverlayForTS6.Core.Config;
using OverlayForTS6.Core.State;

namespace OverlayForTS6.App.Overlay;

/// <summary>
/// Строка оверлея (ARCHITECTURE §8). Переиспользуется по <see cref="Id"/>: при обновлении
/// меняются только свойства, а не создаётся новый объект на каждое событие (ARCHITECTURE §17).
/// </summary>
public sealed class RowViewModel : INotifyPropertyChanged
{
    private string _nickname;
    private bool _inputMuted;
    private bool _talking;
    private double _opacity;
    private double _rowHeight;
    private double _iconSize;

    public RowViewModel(ChannelClient client, OverlayOptions options)
    {
        Id = client.Id;
        _nickname = client.Nickname;
        _inputMuted = client.InputMuted;
        _talking = client.Talking;
        _opacity = OpacityFor(client, options);
        _rowHeight = options.RowHeight;
        _iconSize = options.FontSize;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Id { get; }

    public string Nickname => _nickname;

    public bool InputMuted => _inputMuted;

    public bool Talking => _talking;

    public double Opacity => _opacity;

    public double RowHeight => _rowHeight;

    /// <summary>Размер иконки выключенного микрофона; растёт вместе с шрифтом из конфига.</summary>
    public double IconSize => _iconSize;

    public void Update(ChannelClient client, OverlayOptions options)
    {
        Set(ref _nickname, client.Nickname, nameof(Nickname));
        Set(ref _inputMuted, client.InputMuted, nameof(InputMuted));
        Set(ref _talking, client.Talking, nameof(Talking));
        Set(ref _opacity, OpacityFor(client, options), nameof(Opacity));
        Set(ref _rowHeight, options.RowHeight, nameof(RowHeight));
        Set(ref _iconSize, options.FontSize, nameof(IconSize));
    }

    private static double OpacityFor(ChannelClient client, OverlayOptions options) =>
        client.Talking ? options.OpacityTalking : options.OpacityIdle;

    private void Set<T>(ref T field, T value, string propertyName)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
