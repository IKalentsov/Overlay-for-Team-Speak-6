using OverlayForTS6.Core.Config;
using OverlayForTS6.Core.State;

namespace OverlayForTS6.App.Overlay;

internal sealed class RowVisual(ChannelClient client, double opacity)
{
    public ChannelClient Client { get; private set; } = client;
    private double _from = opacity, _to = opacity;
    private long _start;
    public const int Duration = 120;

    public double Opacity(long now) =>
        _from + (_to - _from) * Math.Clamp((now - _start) / (double)Duration, 0, 1);

    public bool Animating(long now) => _from != _to && now - _start < Duration;

    public bool Update(ChannelClient next, double target, long now)
    {
        bool layout = next.Nickname != Client.Nickname || next.InputMuted != Client.InputMuted
            || next.MutedSpeech != Client.MutedSpeech;
        Client = next;
        if (_to != target)
        {
            _from = Opacity(now);
            _start = now;
            _to = target;
        }
        return layout;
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
