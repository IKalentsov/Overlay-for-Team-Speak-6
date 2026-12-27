using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using OverlayForTS6.App.Overlay;
using OverlayForTS6.App.Shell;
using OverlayForTS6.Core.Config;
using OverlayForTS6.Core.Logging;
using OverlayForTS6.Core.State;
using OverlayForTS6.Core.TeamSpeak;
using OverlayForTS6.Core.Updates;

namespace OverlayForTS6.App;

/// <summary>Точка входа и composition root: конфиг, лог, трей, окно, супервизор TS (ARCHITECTURE §4, §5).</summary>
public partial class App : Application
{
    /// <summary>Столько окно живёт без канала/TS, потом закрывается и отдаёт WPF-память (§17).</summary>
    private static readonly TimeSpan IdleCloseDelay = TimeSpan.FromMinutes(10);

    private const long LogMaxBytes = 1_048_576;

    private FileLog? _log;
    private ConfigWatcher? _watcher;
    private TrayIcon? _tray;
    private OverlayWindow? _window;
    private TeamSpeakConnectionSupervisor? _supervisor;
    private Task? _supervisorTask;
    private SingleInstance? _singleInstance;
    private Hotkeys? _hotkeys;
    private DispatcherTimer? _idleTimer;
    private readonly CancellationTokenSource _updates = new();
    private Task? _updateTask;

    private readonly Dictionary<int, RowViewModel> _rowsById = [];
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

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new SingleInstance();
        if (!_singleInstance.IsFirst)
        {
            // Второй запуск: будим первый экземпляр и выходим, не создавая трей и окно (§10).
            _singleInstance.Signal();
            _singleInstance.Dispose();
            _singleInstance = null;
            Shutdown(0);
            return;
        }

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

        _tray = new TrayIcon(_log);
        _tray.SetLoggingEnabled(_loggingEnabled);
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

        _hotkeys = new Hotkeys(_log);
        ApplyHotkeys(showFailures: true);

        _singleInstance.Listen(() =>
        {
            try
            {
                Dispatcher.BeginInvoke(OnSecondInstance);
            }
            catch (InvalidOperationException)
            {
                // диспетчер уже остановлен — приложение выходит
            }
        });

        _idleTimer = new DispatcherTimer { Interval = IdleCloseDelay };
        _idleTimer.Tick += OnIdleTimerTick;

        _ = StartConnectionAsync();
        _updateTask = Task.Run(() => MonitorReleasesAsync(_updates.Token));
    }

    private async Task MonitorReleasesAsync(CancellationToken token)
    {
        var version = typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        var statePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OverlayForTS6", "next-check");
        var check = new ReleaseCheck(statePath, version);
        try
        {
            while (!token.IsCancellationRequested)
            {
                ReleaseResult result;
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 4_194_304 })
                {
                    result = await check.RunAsync(http, DateTimeOffset.UtcNow, token);
                }

                await Dispatcher.InvokeAsync(() =>
                {
                    if (result.Tag is { } tag)
                    {
                        _tray?.OfferUpdate(tag, consent => result.Respond(consent, Open));
                    }
                    else
                    {
                        _tray?.ClearUpdate();
                    }
                }, DispatcherPriority.Background, token);

                var delay = result.NextCheck - DateTimeOffset.UtcNow;
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(delay.TotalSeconds, 1, 86400)), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Приложение закрывается.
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
        Dispatcher.BeginInvoke(() =>
        {
            if (_shuttingDown)
            {
                return;
            }

            _tray?.SetStatus(status.Message, status.Live);
        });
    }

    private void OnSnapshotChanged(object? sender, ChannelSnapshot snapshot)
    {
        Dispatcher.BeginInvoke(() => ApplySnapshot(snapshot));
    }

    private void OnApiKeyChanged(object? sender, string apiKey)
    {
        Dispatcher.BeginInvoke(() => PersistApiKey(apiKey));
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
    /// закрывается и WPF-память отдаётся; вход в канал таймер останавливает (§17).
    /// </summary>
    private void UpdateIdleTimer()
    {
        if (_idleTimer is null)
        {
            return;
        }

        if (_window is null || _snapshot.InChannel)
        {
            if (_idleTimer.IsEnabled)
            {
                _idleTimer.Stop();
            }

            return;
        }

        if (!_idleTimer.IsEnabled)
        {
            _idleTimer.Start();
        }
    }

    private void OnIdleTimerTick(object? sender, EventArgs e)
    {
        if (_shuttingDown)
        {
            return;
        }

        if (_window is null)
        {
            _idleTimer?.Stop();
            return;
        }

        if (_window.IsDragging)
        {
            // не закрываем окно из-под мыши; следующий тик проверит снова
            return;
        }

        _log?.Info($"idle: no channel for {IdleCloseDelay.TotalSeconds:0}s, closing overlay window");
        CloseOverlayWindow();
        _idleTimer?.Stop();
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
    private void LogRows(ChannelSnapshot snapshot, IReadOnlyList<RowViewModel> rows)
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

    private static (string Nickname, bool InputMuted, bool Talking) State(RowViewModel row) =>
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

        _config = _config with { TeamSpeak = _config.TeamSpeak with { ApiKey = apiKey } };
        try
        {
            ConfigLoader.Save(_configPath, _config);
            _log?.Info(string.IsNullOrEmpty(apiKey) ? "apiKey cleared in config" : "apiKey saved to config");
        }
        catch (Exception ex)
        {
            _log?.Warn($"could not save apiKey: {ex.Message}");
        }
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

        _config = _config with { LogLevel = _loggingEnabled ? "info" : "off" };
        try
        {
            ConfigLoader.Save(_configPath, _config);
        }
        catch (Exception ex)
        {
            _log?.Warn($"could not save logLevel: {ex.Message}");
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

        var window = EnsureWindow();
        window.ApplyTheme(_config.Overlay);
        window.SetRows(rows);

        if (_userHidden)
        {
            window.HideOverlay();
        }
        else
        {
            window.ShowOverlay();
        }
    }

    /// <summary>Строки канала: ShowSelf → правило §6 → RowViewModel; строки переиспользуются по Id.</summary>
    private List<RowViewModel> BuildRows()
    {
        if (!_snapshot.InChannel)
        {
            _rowsById.Clear();
            return [];
        }

        var options = _config.Overlay;
        var clients = _snapshot.CurrentChannelClients;
        if (!options.ShowSelf)
        {
            clients = clients.Where(client => client.Id != _snapshot.SelfClientId).ToList();
        }
        var selected = RowSelector.Select(clients, options.MaxRows);

        var rows = new List<RowViewModel>(selected.Count);
        foreach (var client in selected)
        {
            if (_rowsById.TryGetValue(client.Id, out var row))
            {
                row.Update(client, options);
            }
            else
            {
                row = new RowViewModel(client, options);
                _rowsById[client.Id] = row;
            }

            rows.Add(row);
        }

        if (_rowsById.Count > rows.Count)
        {
            var visible = rows.Select(row => row.Id).ToHashSet();
            foreach (var id in _rowsById.Keys.Where(id => !visible.Contains(id)).ToList())
            {
                _rowsById.Remove(id);
            }
        }

        return rows;
    }

    private OverlayWindow EnsureWindow()
    {
        if (_window is null)
        {
            _window = new OverlayWindow();
            _window.Moved += OnOverlayMoved;
            _window.Closed += OnOverlayClosed;
            _log!.Info("overlay window created");
        }

        return _window;
    }

    /// <summary>Окно закрыли (idle или выход): забываем его; в следующий раз создадим заново.</summary>
    private void OnOverlayClosed(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, _window))
        {
            _window = null;
            _rowsById.Clear();
            _log?.Info("overlay window closed");
        }
    }

    private void CloseOverlayWindow()
    {
        if (_window is null)
        {
            return;
        }

        // Closed синхронно обнулит _window и очистит строки (OnOverlayClosed)
        _window.Close();
    }

    /// <summary>Режим перемещения: окно на 10 секунд перестаёт быть click-through (ARCHITECTURE §7).</summary>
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

    private void OnOverlayMoved(object? sender, Point position)
    {
        if (_shuttingDown)
        {
            return;
        }

        var x = (int)position.X;
        var y = (int)position.Y;
        _config = _config with { Overlay = _config.Overlay with { X = x, Y = y } };

        try
        {
            ConfigLoader.Save(_configPath, _config);
            _log?.Info($"overlay moved to x={x}, y={y}");
        }
        catch (Exception ex)
        {
            _log?.Warn($"could not save overlay position: {ex.Message}");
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
        Dispatcher.BeginInvoke(() =>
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

        _idleTimer?.Stop();
        _idleTimer = null;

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

        _updates.Dispose();

        CloseOverlayWindow();

        _tray?.Dispose();
        _tray = null;

        _hotkeys?.Dispose();
        _hotkeys = null;

        _singleInstance?.Dispose();
        _singleInstance = null;

        _log?.Info("stopped");
        _log?.Dispose();
        _log = null;

        Shutdown();
    }
}
