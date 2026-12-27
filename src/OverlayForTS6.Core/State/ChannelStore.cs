using OverlayForTS6.Core.TeamSpeak;

namespace OverlayForTS6.Core.State;

/// <summary>
/// Хранилище снимка: reducer вызывается под коротким lock, наружу отдаётся иммутабельный снимок
/// (ARCHITECTURE §5). Событие, которое смысла не изменило, возвращается тем же объектом.
/// </summary>
public sealed class ChannelStore
{
    private readonly Lock _gate = new();
    private ChannelSnapshot _snapshot = ChannelSnapshot.Empty;

    public ChannelSnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _snapshot;
            }
        }
    }

    public ChannelSnapshot Set(ChannelSnapshot snapshot)
    {
        lock (_gate)
        {
            _snapshot = snapshot;
            return _snapshot;
        }
    }

    public ChannelSnapshot Apply(TeamSpeakEvent evt)
    {
        lock (_gate)
        {
            _snapshot = ChannelReducer.Apply(_snapshot, evt);
            return _snapshot;
        }
    }

    public ChannelSnapshot Reset()
    {
        lock (_gate)
        {
            _snapshot = ChannelSnapshot.Empty;
            return _snapshot;
        }
    }
}
