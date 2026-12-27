namespace OverlayForTS6.Core.Logging;

public interface ILog
{
    void Write(LogLevel level, string message);
}

public static class LogExtensions
{
    public static void Trace(this ILog log, string message) => log.Write(LogLevel.Trace, message);

    public static void Debug(this ILog log, string message) => log.Write(LogLevel.Debug, message);

    public static void Info(this ILog log, string message) => log.Write(LogLevel.Info, message);

    public static void Warn(this ILog log, string message) => log.Write(LogLevel.Warn, message);

    public static void Error(this ILog log, string message) => log.Write(LogLevel.Error, message);
}

/// <summary>
/// Лог рядом с exe с роллингом по размеру: 1 МБ → <c>overlay.log.old</c> (ARCHITECTURE §10).
/// По умолчанию может быть выключен: файл не создаётся и не пишется, пока не включат из трея.
/// </summary>
public sealed class FileLog : ILog, IDisposable
{
    private readonly string _path;
    private readonly long _maxBytes;
    private readonly Lock _gate = new();
    private int _minLevelValue;
    private StreamWriter? _writer;
    private long _writtenBytes;
    private bool _disposed;

    public FileLog(
        string path,
        long maxBytes = 1_048_576,
        LogLevel minLevel = LogLevel.Debug)
    {
        _path = Path.GetFullPath(path);
        _maxBytes = maxBytes;
        _minLevelValue = (int)minLevel;

        if (minLevel != LogLevel.Off)
        {
            Open();
        }
    }

    public bool IsEnabled => Volatile.Read(ref _minLevelValue) != (int)LogLevel.Off;

    public void SetMinLevel(LogLevel level)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (level == LogLevel.Off)
            {
                Volatile.Write(ref _minLevelValue, (int)level);
                _writer?.Dispose();
                _writer = null;
                return;
            }

            // Сначала открываем файл: если не вышло, уровень остаётся прежним.
            if (_writer is null)
            {
                Open();
            }

            Volatile.Write(ref _minLevelValue, (int)level);
        }
    }

    public void Write(LogLevel level, string message)
    {
        if ((int)level < Volatile.Read(ref _minLevelValue))
        {
            return;
        }

        var singleLine = message.ReplaceLineEndings(" ");
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {LogLevels.ToConfigValue(level),-5} {singleLine}{Environment.NewLine}";

        lock (_gate)
        {
            if (_disposed || (int)level < _minLevelValue)
            {
                return;
            }

            if (_writer is null)
            {
                Open();
            }

            if (_writtenBytes + line.Length > _maxBytes)
            {
                Roll();
            }

            _writer!.Write(line);
            _writer.Flush();
            _writtenBytes += line.Length;
        }
    }

    private void Open()
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var stream = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        _writtenBytes = stream.Length;
        _writer = new StreamWriter(stream);
    }

    private void Roll()
    {
        _writer?.Dispose();
        _writer = null;

        var old = _path + ".old";
        try
        {
            if (File.Exists(old))
            {
                File.Delete(old);
            }

            if (File.Exists(_path))
            {
                File.Move(_path, old);
            }
        }
        catch (IOException)
        {
            // чужой процесс держит файл — продолжаем писать в текущий, лог важнее ротации
        }

        Open();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _writer?.Dispose();
            _writer = null;
        }
    }
}

public sealed class NullLog : ILog
{
    public static NullLog Instance { get; } = new();

    public void Write(LogLevel level, string message)
    {
    }
}