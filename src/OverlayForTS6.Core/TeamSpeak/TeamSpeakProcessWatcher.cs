using System.Diagnostics;
using OverlayForTS6.Core.Logging;

namespace OverlayForTS6.Core.TeamSpeak;

/// <summary>Живой процесс TS глазами супервизора. Отдельный интерфейс — чтобы тестировать Process.Exited.</summary>
public interface ITeamSpeakProcess : IDisposable
{
    bool IsRunning { get; }

    event EventHandler? Exited;
}

/// <summary>
/// Проверка «запущен ли процесс TS» до любой попытки соединения (ARCHITECTURE §3) и отслеживание
/// закрытия через <see cref="Process.Exited"/>, а не опросом.
/// </summary>
public sealed class TeamSpeakProcessWatcher : ITeamSpeakProcess
{
    private readonly Process _process;
    private bool _disposed;

    private TeamSpeakProcessWatcher(Process process)
    {
        _process = process;
        _process.EnableRaisingEvents = true;
        _process.Exited += OnExited;
    }

    public event EventHandler? Exited;

    public bool IsRunning
    {
        get
        {
            if (_disposed)
            {
                return false;
            }

            try
            {
                return !_process.HasExited;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return false;
            }
        }
    }

    /// <summary>Возвращает watcher уже запущенного процесса или null, если процесса нет.</summary>
    public static ITeamSpeakProcess? TryStart(string processName, ILog? log = null)
    {
        var name = NormalizeName(processName);
        if (name.Length == 0)
        {
            return null;
        }

        Process[] matches;
        try
        {
            matches = Process.GetProcessesByName(name);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            log?.Warn($"cannot look up process \"{name}\": {ex.Message}");
            return null;
        }

        Process? chosen = null;
        try
        {
            foreach (var process in matches)
            {
                if (chosen is null && !process.HasExited)
                {
                    chosen = process;
                    continue;
                }

                process.Dispose();
            }

            if (chosen is null)
            {
                return null;
            }

            var watcher = new TeamSpeakProcessWatcher(chosen);
            if (!watcher.IsRunning)
            {
                watcher.Dispose();
                return null;
            }

            return watcher;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            log?.Warn($"cannot watch process \"{name}\": {ex.Message}");
            chosen?.Dispose();
            return null;
        }
    }

    /// <summary>«TeamSpeak.exe» и путь к exe приводим к имени процесса без расширения.</summary>
    public static string NormalizeName(string? processName)
    {
        var trimmed = processName?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return "";
        }

        var fileName = Path.GetFileNameWithoutExtension(trimmed);
        return fileName.Trim();
    }

    private void OnExited(object? sender, EventArgs e)
    {
        Exited?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _process.Exited -= OnExited;
        _process.Dispose();
    }
}
