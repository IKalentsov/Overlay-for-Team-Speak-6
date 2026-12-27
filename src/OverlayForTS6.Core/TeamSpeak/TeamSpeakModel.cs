namespace OverlayForTS6.Core.TeamSpeak;

/// <summary>Поля клиента, которые нужны оверлею (ARCHITECTURE §2.1).</summary>
public sealed record ClientProperties(
    string Nickname,
    string UniqueIdentifier,
    bool InputMuted,
    bool InputHardware,
    bool InputDeactivated,
    bool OutputMuted,
    bool OutputOnlyMuted,
    bool IsMuted,
    bool Away,
    bool? FlagTalking);

/// <summary>Канал в плоском виде: auth присылает rootChannels + subChannels, нам нужен список.</summary>
public sealed record TeamSpeakChannel(int Id, int ParentId, int Order, string Name);
