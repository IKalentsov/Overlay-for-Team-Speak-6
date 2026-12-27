namespace OverlayForTS6.Core.TeamSpeak;

/// <summary>
/// Один сеанс Remote Apps: коннект + auth, типизированные события, ожидание обрыва.
/// Абстракция нужна супервизору, чтобы повторы и ветки auth тестировались без сокета.
/// </summary>
public interface IRemoteAppsClient : IAsyncDisposable
{
    /// <summary>Запрос auth отправлен. Пока ответа нет, ключ может ждать подтверждения в клиенте.</summary>
    event EventHandler? AuthRequested;

    /// <summary>Разобранное событие; сырой JSON сюда не попадает.</summary>
    event EventHandler<TeamSpeakEvent>? EventReceived;

    /// <summary>Подключиться и дождаться ответа auth. Бросок = соединения/ключа нет.</summary>
    Task<AuthSnapshot> ConnectAsync(CancellationToken ct);

    /// <summary>Завершается, когда сокет закрылся после успешного auth.</summary>
    Task WaitForDisconnectAsync(CancellationToken ct);
}

/// <summary>Сокет закрылся до ответа auth, а ключ был непустой: считаем, что клиент его отклонил.</summary>
public sealed class AuthRejectedException(string message) : Exception(message);

/// <summary>Сокет закрылся до ответа auth, ключа не было: пользователь отклонил подтверждение.</summary>
public sealed class AuthPendingCanceledException(string message) : Exception(message);
