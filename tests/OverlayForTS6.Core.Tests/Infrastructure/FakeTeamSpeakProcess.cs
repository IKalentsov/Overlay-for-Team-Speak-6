using OverlayForTS6.Core.TeamSpeak;

namespace OverlayForTS6.Core.Tests.Infrastructure;

/// <summary>Процесс TS без реального Process: можно проверить «запущен/нет» и Process.Exited.</summary>
public sealed class FakeTeamSpeakProcess : ITeamSpeakProcess
{
    private bool _running;

    public FakeTeamSpeakProcess(bool running = true) => _running = running;

    public bool IsRunning => _running;

    public event EventHandler? Exited;

    public void Exit()
    {
        if (!_running)
        {
            return;
        }

        _running = false;
        Exited?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
    }
}
