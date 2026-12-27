using OverlayForTS6.Core.Logging;

namespace OverlayForTS6.Core.Tests.Infrastructure;

/// <summary>Лог для проверок: держит записи в памяти, чтобы тест видел точные сообщения.</summary>
public sealed class RecordingLog : ILog
{
    private readonly Lock _gate = new();
    private readonly List<(LogLevel Level, string Message)> _entries = [];

    public IReadOnlyList<(LogLevel Level, string Message)> Entries
    {
        get
        {
            lock (_gate)
            {
                return _entries.ToList();
            }
        }
    }

    public string Text => string.Join(Environment.NewLine, Entries.Select(entry => entry.Message));

    public void Write(LogLevel level, string message)
    {
        lock (_gate)
        {
            _entries.Add((level, message));
        }
    }

    public bool Contains(string fragment) =>
        Entries.Any(entry => entry.Message.Contains(fragment, StringComparison.Ordinal));
}
