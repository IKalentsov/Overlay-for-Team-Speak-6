using System.IO;
using System.Net.Http;
using System.Reflection;
using static OverlayForTS6.App.Shell.Native;
using OverlayForTS6.App.Overlay;
using OverlayForTS6.App.Shell;
using OverlayForTS6.Core.Config;
using OverlayForTS6.Core.Logging;
using OverlayForTS6.Core.State;
using OverlayForTS6.Core.TeamSpeak;
using OverlayForTS6.Core.Updates;

namespace OverlayForTS6.App;

/// <summary>Точка входа и composition root: конфиг, лог, трей, окно, супервизор TS (ARCHITECTURE §4, §5).</summary>
internal sealed class App(MessageLoop loop)
{
    /// <summary>Столько окно живёт без канала/TS, потом закрывается и отдаёт память буфера (§17).</summary>
    private static readonly TimeSpan IdleCloseDelay = TimeSpan.FromMinutes(10);

    private const long LogMaxBytes = 1_048_576;

    private FileLog? _log;
    private ConfigWatcher? _watcher;
    private TrayIcon? _tray;
    private OverlayWindow? _window;
    private TeamSpeakConnectionSupervisor? _supervisor;
    private Task? _supervisorTask;
    private Hotkeys? _hotkeys;
    private bool _idleTimer;
    private readonly CancellationTokenSource _updates = new();
    private readonly HttpClient _github = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 4_194_304
    };
    private static readonly string Version = typeof(App).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
    private readonly ReleaseCheck _check = new(Version);
    private Task? _updateTask;
    private bool _manual, _installing;
    private UpdateInstall? _install;

    private readonly List<int> _loggedClientIds = [];
    private readonly Dictionary<int, (string Nickname, bool InputMuted, bool Talking)> _loggedRows = [];

    private OverlayConfig _config = new();
    private ChannelSnapshot _snapshot = ChannelSnapshot.Empty;
    private string _configPath = "";
    private string _logPath = "";
    private bool _userHidden;
    private bool _shuttingDown;
    private bool _loggingEnabled;
    private int _connectionVersion;
    private int _loggedClientId;

    [STAThread]
    public static void Main()
    {
        using var instance = new SingleInstance();
        if (!instance.IsFirst)
        {
            instance.Signal();
            return;
        }

        using var ui = new MessageLoop();
        var app = new App(ui);
        app.Start(instance);
        ui.BeginInvoke(UpdateInstall.ConfirmStartup);
        ui.Run();
        if (app._install is { } install)
        {
            instance.Dispose();
            install.Apply();
        }
    }

    private bool ProcessMessage(nint hwnd, int msg, nint w, nint l)
    {
        if (hwnd != loop.Handle) return _window?.Process(hwnd, msg, w, l) == true;
        switch (msg)
        {
            case Close:
                _ = ShutdownAsync();
                return true;
            case 0x312: // WM_HOTKEY
                if (!_shuttingDown) _hotkeys?.Invoke((int)w);
                return true;
            case WmTimer when w == 1:
                if (_idleTimer && !_snapshot.InChannel)
                {
                    _log?.Info("idle: no channel for 600s, closing overlay window");
                    CloseOverlayWindow();
                    UpdateIdleTimer();
                }
                return true;
            default:
                return !_shuttingDown && _tray?.Process(msg, l) == true;
        }
    }

    private void Start(SingleInstance instance)
    {
        loop.Message += ProcessMessage;
        loop.Failed += ex => _log?.Error($"window message failed: {ex}");
        _configPath = Path.Combine(AppContext.BaseDirectory, "overlay.json");
        _logPath = Path.Combine(AppContext.BaseDirectory, "overlay.log");

        var loaded = ConfigLoader.Load(_configPath);
        _config = loaded.Config;

        var level = ParseLogLevel(_config.LogLevel);
        _loggingEnabled = level != LogLevel.Off;
        _log = new FileLog(
            _logPath,
            maxBytes: LogMaxBytes,
            minLevel: level);
        foreach (var issue in loaded.Issues)
        {
            _log.Warn($"config: {issue}");
        }

        _log.Info($"started, config={_configPath} ({loaded.Status})");

        _tray = new TrayIcon(loop.Handle, _log);
        _tray.SetLoggingEnabled(_loggingEnabled);
        _tray.CheckUpdatesClicked += (_, _) => CheckUpdates(manual: true);
        _tray.CheckConnectionClicked += (_, _) => _ = StartConnectionAsync();
        _tray.MoveOverlayClicked += (_, _) => BeginMoveOverlay();
        _tray.ToggleVisibleClicked += (_, _) => ToggleVisibility();
        _tray.OpenConfigClicked += (_, _) => Open(_configPath);
        _tray.OpenLogClicked += (_, _) => OpenLog();
        _tray.ToggleLoggingClicked += (_, _) => ToggleLogging();
        _tray.ExitClicked += (_, _) => _ = ShutdownAsync();

        _watcher = new ConfigWatcher(_configPath);
        _watcher.Reloaded += OnConfigReloaded;
        _watcher.Start();

        _hotkeys = new Hotkeys(_log, loop.Handle);
        ApplyHotkeys(showFailures: true);

        instance.Listen(() => loop.BeginInvoke(OnSecondInstance));

        _ = StartConnectionAsync();
        CheckUpdates(manual: false);
    }

    private void CheckUpdates(bool manual)
    {
        if (_installing || _shuttingDown) return;
        _manual |= manual;
        if (_updateTask is { IsCompleted: false }) return;
        _tray?.ClearUpdate();
        _updateTask = ShowResultAsync(manual
            ? _check.ManualAsync(_github, _updates.Token)
            : _check.StartAsync(_github, _updates.Token));
    }

    private async Task ShowResultAsync(Task<ReleaseResult> request)
    {
        var result = await request;
        if (_shuttingDown) return;
        if (result.Tag is { } tag)
        {
            _tray?.OfferUpdate(tag, consent => result.Respond(consent, BeginInstall, UpdateDialog.ConfirmReset));
        }
        else if (_manual)
        {
            _tray?.ShowMessage("Обновления", result.Failed
                ? "Не удалось проверить обновления. Повторите проверку из трея."
                : "Установлена последняя версия");
        }
        _manual = false;
    }

    private void BeginInstall(ReleaseResult result)
    {
        if (_installing || _shuttingDown) return;
        _installing = true;
        _tray?.ShowMessage("Обновления", $"Загружаем {result.Tag}…");
        _updateTask = PrepareAsync(result, _updates.Token);
    }

    private async Task PrepareAsync(ReleaseResult result, CancellationToken token)
    {
        try
        {
            if (Environment.ProcessPath is not { } exe ||
                !Path.GetFileName(exe).Equals("OverlayForTS6.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Для установки запустите OverlayForTS6.exe из релиза.");
            var install = new UpdateInstall(exe, result);
            await Task.Run(() => install.DownloadAsync(_github, Version, token), token);
            if (_shuttingDown)
            {
                install.Discard();
                return;
            }
            _install = install;
            loop.BeginInvoke(() => _ = ShutdownAsync());
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _installing = false;
            if (!_shuttingDown) UpdateDialog.Show(result, ex);
        }
    }

    private static LogLevel ParseLogLevel(string text) =>
        LogLevels.TryParse(text, out var level) ? level : LogLevel.Off;

    /// <summary>Создаёт новый супервизор: проверка процесса, повторы, auth, события (ARCHITECTURE §3).</summary>
    private async Task StartConnectionAsync()
    {
        if (_shuttingDown || _log is null)
        {
            return;
        }

        var version = ++_connectionVersion;
        await StopConnectionAsync();
        if (_shuttingDown || version != _connectionVersion)
        {
            return;
        }

        // Старые данные не показываем, пока новый сеанс не пришлёт auth-снимок.
        _snapshot = ChannelSnapshot.Empty;
        _window?.HideOverlay();
        UpdateIdleTimer();

        var supervisor = new TeamSpeakConnectionSupervisor(_config.TeamSpeak, _log);
        supervisor.StatusChanged += OnStatusChanged;
        supervisor.SnapshotChanged += OnSnapshotChanged;
        supervisor.ApiKeyChanged += OnApiKeyChanged;

        _supervisor = supervisor;
        _supervisorTask = supervisor.RunAsync(CancellationToken.None);
        _ = ObserveSupervisorAsync(_supervisorTask);
    }

    private async Task ObserveSupervisorAsync(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception ex)
        {
            _log?.Error($"connection supervisor crashed: {ex}");
        }
    }

    private async Task StopConnectionAsync()
    {
        var supervisor = _supervisor;
        var task = _supervisorTask;
        _supervisor = null;
        _supervisorTask = null;

        if (supervisor is null)
        {
            return;
        }

        supervisor.StatusChanged -= OnStatusChanged;
        supervisor.SnapshotChanged -= OnSnapshotChanged;
        supervisor.ApiKeyChanged -= OnApiKeyChanged;

        await supervisor.DisposeAsync();
        if (task is not null)
        {
            try
            {
                await task.WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (Exception)
            {
                // супервизор не успел остановиться — приложение всё равно завершается
            }
        }
    }

    private void OnStatusChanged(object? sender, ConnectionStatus status)
    {
        loop.BeginInvoke(() =>
        {
            if (_shuttingDown || sender != _supervisor) return;
            _tray?.SetStatus(status.Message, status.Live);
        });
    }

    private void OnSnapshotChanged(object? sender, ChannelSnapshot snapshot)
    {
        loop.BeginInvoke(() => { if (sender == _supervisor) ApplySnapshot(snapshot); });
    }

    private void OnApiKeyChanged(object? sender, string apiKey)
    {
        loop.BeginInvoke(() => { if (sender == _supervisor) PersistApiKey(apiKey); });
    }

    private void ApplySnapshot(ChannelSnapshot snapshot)
    {
        if (_shuttingDown)
        {
            return;
        }

        _snapshot = snapshot;
        RefreshRows();
        UpdateIdleTimer();
    }

    /// <summary>
    /// Окно нужно только при канале. Нет канала/TS — заводим таймер: через IdleCloseDelay окно
    /// закрывается и память буфера отдаётся; вход в канал таймер останавливает (§17).
    /// </summary>
    private void UpdateIdleTimer()
    {
        bool start = !_shuttingDown && _window != null && !_snapshot.InChannel;
        if (_idleTimer == start) return;
        if (start)
            _idleTimer = SetTimer(loop.Handle, 1, (uint)IdleCloseDelay.TotalMilliseconds, 0) != 0;
        else
        {
            KillTimer(loop.Handle, 1);
            _idleTimer = false;
        }
    }

    /// <summary>Перерегистрирует хоткеи из конфига; занятые комбинации — лог и подсказка в трее (§10).</summary>
    private void ApplyHotkeys(bool showFailures)
    {
        if (_hotkeys is null)
        {
            return;
        }

        var bindings = new Hotkeys.Binding[]
        {
            new(_config.Hotkeys.MoveMode, "Перемещение оверлея", BeginMoveOverlay),
            new(_config.Hotkeys.ToggleVisible, "Показать/скрыть оверлей", ToggleVisibility),
        };

        var errors = _hotkeys.Apply(bindings);
        foreach (var error in errors)
        {
            _log?.Warn($"hotkey: {error}");
        }

        _log?.Info($"hotkeys: {bindings.Length - errors.Count} of {bindings.Length} registered");
        if (errors.Count > 0 && showFailures)
        {
            _tray?.ShowMessage("Горячие клавиши", string.Join(Environment.NewLine, errors));
        }
    }

    /// <summary>Второй экземпляр разбудил первый: показываем оверлей (если есть канал) и подсказку.</summary>
    private void OnSecondInstance()
    {
        if (_shuttingDown)
        {
            return;
        }

        _log?.Info("second instance launched, activating");

        if (_snapshot.InChannel)
        {
            _userHidden = false;
            RefreshRows();
        }

        _tray?.ShowMessage(
            "Overlay for TeamSpeak 6",
            "Приложение уже запущено — вторая копия закрылась.");
    }

    /// <summary>
    /// Лог модели: смена канала или состава канала — весь список; иначе только изменившиеся
    /// строки, чтобы речь не переписывала список на каждое событие.
    /// </summary>
    private void LogRows(ChannelSnapshot snapshot, IReadOnlyList<ChannelClient> rows)
    {
        if (!_loggingEnabled || _log is null)
        {
            return;
        }

        var clientIds = snapshot.CurrentChannelClients.Select(client => client.Id).ToList();
        if (_loggedClientId != snapshot.CurrentChannelId || !clientIds.SequenceEqual(_loggedClientIds))
        {
            _loggedClientId = snapshot.CurrentChannelId;
            _loggedClientIds.Clear();
            _loggedClientIds.AddRange(clientIds);
            _loggedRows.Clear();
            foreach (var row in rows)
            {
                _loggedRows[row.Id] = State(row);
            }

            foreach (var line in ChannelModelText.Describe(snapshot, _config.Overlay.ShowSelf))
            {
                _log.Info($"model: {line}");
            }

            return;
        }

        var visible = rows.Select(row => row.Id).ToHashSet();
        foreach (var id in _loggedRows.Keys.Where(id => !visible.Contains(id)).ToList())
        {
            _log.Info($"model: row removed: \"{_loggedRows[id].Nickname}\"");
            _loggedRows.Remove(id);
        }

        foreach (var row in rows)
        {
            var state = State(row);
            if (_loggedRows.TryGetValue(row.Id, out var previous))
            {
                if (previous == state)
                {
                    continue;
                }

                _loggedRows[row.Id] = state;
                _log.Info($"model: \"{row.Nickname}\" talking={(row.Talking ? "yes" : "no")} " +
                          $"inputMuted={(row.InputMuted ? "yes" : "no")}");
            }
            else
            {
                _loggedRows[row.Id] = state;
                _log.Info($"model: row added: \"{row.Nickname}\" talking={(row.Talking ? "yes" : "no")} " +
                          $"inputMuted={(row.InputMuted ? "yes" : "no")}");
            }
        }
    }

    private static (string Nickname, bool InputMuted, bool Talking) State(ChannelClient row) =>
        (row.Nickname, row.InputMuted, row.Talking);

    private void ClearLoggedRows()
    {
        _loggedClientId = 0;
        _loggedClientIds.Clear();
        _loggedRows.Clear();
    }

    private void PersistApiKey(string apiKey)
    {
        if (_config.TeamSpeak.ApiKey == apiKey)
        {
            return;
        }

        var previous = _config.TeamSpeak;
        _config = _config with { TeamSpeak = previous with { ApiKey = apiKey } };
        try
        {
            ConfigLoader.SaveApiKey(_configPath, previous, apiKey);
            _log?.Info(string.IsNullOrEmpty(apiKey) ? "apiKey cleared in config" : "apiKey saved to config");
        }
        catch (Exception)
        {
            WarnSaveFailed();
        }
    }

    private void WarnSaveFailed()
    {
        _log?.Warn("could not save config: file changed, invalid or unavailable");
        _tray?.ShowMessage("Настройки не сохранены", "Файл overlay.json изменился, повреждён или недоступен. Проверьте его и повторите действие.");
    }

    /// <summary>Одна кнопка в трее: включить/выключить запись логов; состояние пишется в конфиг.</summary>
    private void ToggleLogging()
    {
        if (_shuttingDown)
        {
            return;
        }

        _loggingEnabled = !_loggingEnabled;
        if (_loggingEnabled)
        {
            try
            {
                _log?.SetMinLevel(LogLevel.Info);
            }
            catch (Exception ex)
            {
                _loggingEnabled = false;
                _tray?.SetLoggingEnabled(false);
                _tray?.ShowMessage("Не удалось включить логи", ex.Message);
                return;
            }

            _tray?.SetLoggingEnabled(true);
            _log?.Info("logging enabled");
        }
        else
        {
            _log?.Info("logging disabled");
            ClearLoggedRows();
            _log?.SetMinLevel(LogLevel.Off);
            _tray?.SetLoggingEnabled(false);
        }

        var previous = _config.LogLevel;
        _config = _config with { LogLevel = _loggingEnabled ? "info" : "off" };
        try
        {
            ConfigLoader.SaveLogLevel(_configPath, previous, _config.LogLevel);
        }
        catch (Exception)
        {
            WarnSaveFailed();
        }
    }

    private void OpenLog()
    {
        if (!_loggingEnabled)
        {
            _tray?.ShowMessage(
                "Логи выключены",
                "Включи «Запись логов» в меню трея, повтори действие — и лог появится.");
            return;
        }

        if (!File.Exists(_logPath))
        {
            _tray?.ShowMessage("Лог пока пуст", "Запись включена, но файл ещё не создан.");
            return;
        }

        Open(_logPath);
    }

    private void RefreshRows()
    {
        var rows = BuildRows();
        LogRows(_snapshot, rows);

        if (rows.Count == 0)
        {
            _window?.HideOverlay();
            return;
        }

        if (_window is null)
        {
            _window = new OverlayWindow(_config.Overlay, OnOverlayMoved);
            _log!.Info("overlay window created");
        }

        if (_userHidden) _window.HideOverlay();
        else _window.Show(rows, _config.Overlay, _snapshot.SelfClientId);
    }

    private IReadOnlyList<ChannelClient> BuildRows()
    {
        var clients = _snapshot.CurrentChannelClients;
        if (!_config.Overlay.ShowSelf)
            clients = clients.Where(client => client.Id != _snapshot.SelfClientId).ToList();
        return RowSelector.Select(clients, _config.Overlay.MaxRows);
    }

    private void CloseOverlayWindow()
    {
        if (_window is null) return;
        _window.Dispose();
        _window = null;
        _log?.Info("overlay window closed");
    }

    private void BeginMoveOverlay()
    {
        if (_shuttingDown)
        {
            return;
        }

        if (_window is null || !_window.IsVisible)
        {
            _log?.Info("move mode ignored: overlay is not visible");
            _tray?.ShowMessage(
                "Перемещение оверлея",
                "Окно не видно. Зайди в канал TeamSpeak — тогда оверлей появится и его можно перетащить.");
            return;
        }

        if (_window.BeginMoveMode())
        {
            _log?.Info("move mode started; drag the overlay within 10s");
            _tray?.ShowMessage(
                "Перемещение оверлея",
                "Перетащи окно мышью. Через 10 секунд режим выключится, позиция сохранится в overlay.json.");
        }
    }

    private void OnOverlayMoved(Pair position)
    {
        if (_shuttingDown)
        {
            return;
        }

        var x = (int)position.X;
        var y = (int)position.Y;
        var previous = _config.Overlay;
        _config = _config with { Overlay = previous with { X = x, Y = y } };

        try
        {
            ConfigLoader.SavePosition(_configPath, previous, x, y);
            _log?.Info($"overlay moved to x={x}, y={y}");
        }
        catch (Exception)
        {
            WarnSaveFailed();
        }
    }

    private void ToggleVisibility()
    {
        if (_shuttingDown)
        {
            return;
        }

        _userHidden = !_userHidden;
        if (_userHidden)
        {
            _window?.HideOverlay();
        }
        else
        {
            RefreshRows();
        }

        _log!.Info($"overlay visibility toggled, userHidden={_userHidden}");
    }

    private void OnConfigReloaded(object? sender, ConfigReloadResult result)
    {
        loop.BeginInvoke(() =>
        {
            if (_shuttingDown)
            {
                return;
            }

            if (result.Config is null)
            {
                foreach (var issue in result.Issues)
                {
                    _log!.Warn($"config: {issue}");
                }

                _log!.Warn("config reload failed, keeping previous values");
                return;
            }

            var previous = _config.TeamSpeak;
            var previousHotkeys = _config.Hotkeys;
            _config = result.Config;

            var level = ParseLogLevel(_config.LogLevel);
            _loggingEnabled = level != LogLevel.Off;
            if (!_loggingEnabled)
            {
                ClearLoggedRows();
            }

            _log!.SetMinLevel(level);
            _tray?.SetLoggingEnabled(_loggingEnabled);

            foreach (var issue in result.Issues)
            {
                _log!.Warn($"config: {issue}");
            }

            _log!.Info($"config reloaded: width={_config.Overlay.Width}, maxRows={_config.Overlay.MaxRows}");

            if (previousHotkeys != _config.Hotkeys)
            {
                _log!.Info("hotkey settings changed, re-registering");
                ApplyHotkeys(showFailures: true);
            }

            if (previous.ProcessName != _config.TeamSpeak.ProcessName ||
                previous.Host != _config.TeamSpeak.Host ||
                previous.Port != _config.TeamSpeak.Port ||
                previous.ApiKey != _config.TeamSpeak.ApiKey)
            {
                _log!.Info("teamSpeak settings changed, restarting connection");
                _ = StartConnectionAsync();
            }

            RefreshRows();
        });
    }

    private void Open(string path)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _log!.Warn($"could not open {path}: {ex.Message}");
        }
    }

    private async Task ShutdownAsync()
    {
        if (_shuttingDown)
        {
            return;
        }

        _shuttingDown = true;
        _log?.Info("shutting down");
        _updates.Cancel();

        UpdateIdleTimer();

        _watcher?.Dispose();
        _watcher = null;

        await StopConnectionAsync();

        if (_updateTask is not null)
        {
            try
            {
                await _updateTask.WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (Exception ex)
            {
                _log?.Warn($"update check stopped: {ex.Message}");
            }
        }

        _github.Dispose();
        _updates.Dispose();

        CloseOverlayWindow();

        _tray?.Dispose();
        _tray = null;

        _hotkeys?.Dispose();
        _hotkeys = null;

        loop.Message -= ProcessMessage;

        _log?.Info("stopped");
        _log?.Dispose();
        _log = null;

        PostQuitMessage(0);
    }
}
