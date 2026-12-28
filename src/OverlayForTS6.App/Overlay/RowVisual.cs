using OverlayForTS6.Core.Config;
using OverlayForTS6.Core.State;

namespace OverlayForTS6.App.Overlay;

internal sealed class RowVisual(ChannelClient client, double opacity)
{
    public ChannelClient Client { get; private set; } = client;
    private double _from = opacity, _to = opacity;
    private long _start;
    private long _warningUntil;
    private const int MinimumWarningMs = 600;
    public const int Duration = 120;
    public bool ShowWarning => Client.MutedSpeech || _warningUntil != 0;

    public double Opacity(long now) =>
        _from + (_to - _from) * Math.Clamp((now - _start) / (double)Duration, 0, 1);

    public bool Animating(long now) => (_from != _to && now - _start < Duration)
        || (_warningUntil != 0 && !Client.MutedSpeech);

    public bool ExpireWarning(long now)
    {
        if (_warningUntil == 0 || now < _warningUntil) return false;
        _warningUntil = 0;
        return !Client.MutedSpeech;
    }

    public bool Update(ChannelClient next, double target, long now, bool isSelf = false)
    {
        bool warning = ShowWarning;
        // При выключении микрофона TS может сбросить активность в том же кадре.
        // Удерживаем только цвет своего значка, не продлевая речь в модели.
        if (!isSelf || !next.InputMuted || next.ChannelId != Client.ChannelId)
            _warningUntil = 0;
        else if (Client.Talking)
            _warningUntil = now + MinimumWarningMs;
        else
            ExpireWarning(now);

        bool layout = next.Nickname != Client.Nickname || next.InputMuted != Client.InputMuted;
        Client = next;
        if (_to != target)
        {
            _from = Opacity(now);
            _start = now;
            _to = target;
        }
        return layout || warning != ShowWarning;
    }
}

internal readonly record struct Metrics(int Width, int Height, int Gap, int Padding, int Font, int IconGap, double Radius)
{
    public static Metrics Scale(OverlayOptions options, int dpi)
    {
        int Pixels(double value) => (int)Math.Round(value * dpi / 96);
        return new(Pixels(options.Width), Pixels(options.RowHeight), Pixels(options.RowGap),
            Pixels(options.Padding), Pixels(options.FontSize), Pixels(6), options.CornerRadius * dpi / 96);
    }

    public int TextLimit => Math.Max(0, Width - Padding * 2 - Font - IconGap);
    public int RowWidth(int text, bool muted) => Math.Min(Width,
        Padding * 2 + Math.Min(TextLimit, text) + (muted ? Font + IconGap : 0));
}
