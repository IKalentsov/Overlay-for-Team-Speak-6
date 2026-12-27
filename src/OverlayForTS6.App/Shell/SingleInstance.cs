namespace OverlayForTS6.App.Shell;

/// <summary>
/// Один экземпляр приложения (ARCHITECTURE §10, §17): Mutex определяет первый запуск,
/// именованное событие передаёт первому экземпляру сигнал «приложение запустили ещё раз».
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\OverlayForTS6.SingleInstance";
    private const string ActivateEventName = @"Local\OverlayForTS6.Activate";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activate;

    private RegisteredWaitHandle? _wait;
    private bool _disposed;

    public SingleInstance()
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        IsFirst = createdNew;

        // Событие создаётся в обоих случаях: второй экземпляр должен успеть разбудить первый,
        // даже если тот ещё не начал ждать.
        _activate = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName, out _);
    }

    public bool IsFirst { get; }

    /// <summary>Первый экземпляр слушает сигнал; callback приходит из пула потоков.</summary>
    public void Listen(Action onActivate)
    {
        _wait = ThreadPool.RegisterWaitForSingleObject(
            _activate,
            (_, _) => onActivate(),
            state: null,
            Timeout.Infinite,
            executeOnlyOnce: false);
    }

    /// <summary>Второй экземпляр будит первый и сразу выходит.</summary>
    public void Signal()
    {
        try
        {
            _activate.Set();
        }
        catch (ObjectDisposedException)
        {
            // первый экземпляр уже завершился — сигналить некому
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _wait?.Unregister(null);
        _wait = null;
        _activate.Dispose();

        if (IsFirst)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // мьютекс уже освобождён или не принадлежит этому потоку
            }
        }

        _mutex.Dispose();
    }
}
