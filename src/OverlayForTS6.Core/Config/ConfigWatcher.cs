namespace OverlayForTS6.Core.Config;

public sealed record ConfigReloadResult(OverlayConfig? Config, IReadOnlyList<string> Issues);

/// <summary>
/// Горячая перезагрузка overlay.json: FileSystemWatcher + debounce, плюс страховочный таймер,
/// потому что watcher теряет события (ARCHITECTURE §9). События приходят на поток таймера —
/// подписчик сам решает, как перебраться в свой поток.
/// </summary>
public sealed class ConfigWatcher : IDisposable
{
    private readonly string _path;
    private readonly string _fileName;
    private readonly string _directory;
    private readonly TimeSpan _debounce;
    private readonly TimeSpan _fallbackPoll;

    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private Timer? _pollTimer;
    private (DateTime WrittenUtc, long Length)? _lastSeen;
    private int _started;
    private volatile bool _disposed;

    public ConfigWatcher(string path, TimeSpan? debounce = null, TimeSpan? fallbackPoll = null)
    {
        _path = Path.GetFullPath(path);
        _fileName = Path.GetFileName(_path);
        _directory = Path.GetDirectoryName(_path) ?? ".";
        _debounce = debounce ?? TimeSpan.FromMilliseconds(300);
        _fallbackPoll = fallbackPoll ?? TimeSpan.FromSeconds(5);
    }

    public event EventHandler<ConfigReloadResult>? Reloaded;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Interlocked.Exchange(ref _started, 1) == 1)
        {
            return;
        }

        _lastSeen = Snapshot();
        _debounceTimer = new Timer(_ => Reload(), null, Timeout.Infinite, Timeout.Infinite);

        _watcher = new FileSystemWatcher(_directory, _fileName)
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
            EnableRaisingEvents = true,
        };
        _watcher.Changed += OnFileChanged;
        _watcher.Created += OnFileChanged;
        _watcher.Renamed += OnRenamed;

        _pollTimer = new Timer(_ => Poll(), null, _fallbackPoll, _fallbackPoll);
    }

    private void OnFileChanged(object sender, FileSystemEventArgs e) => RequestReload();

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        if (string.Equals(Path.GetFileName(e.FullPath), _fileName, StringComparison.OrdinalIgnoreCase))
        {
            RequestReload();
        }
    }

    private void RequestReload()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _debounceTimer?.Change(_debounce, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            // гонка с Dispose — перезагрузка больше не нужна
        }
    }

    private void Poll()
    {
        if (_disposed)
        {
            return;
        }

        if (Snapshot() != _lastSeen)
        {
            RequestReload();
        }
    }

    private void Reload()
    {
        if (_disposed)
        {
            return;
        }

        _lastSeen = Snapshot();
        var result = ConfigLoader.Load(_path);
        Reloaded?.Invoke(this, result.IsUsable
            ? new ConfigReloadResult(result.Config, result.Issues)
            : new ConfigReloadResult(null, result.Issues));
    }

    private (DateTime, long)? Snapshot()
    {
        var info = new FileInfo(_path);
        return info.Exists ? (info.LastWriteTimeUtc, info.Length) : null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Changed -= OnFileChanged;
            _watcher.Created -= OnFileChanged;
            _watcher.Renamed -= OnRenamed;
            _watcher.Dispose();
            _watcher = null;
        }

        _debounceTimer?.Dispose();
        _debounceTimer = null;
        _pollTimer?.Dispose();
        _pollTimer = null;
    }
}
