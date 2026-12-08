namespace VolumeLeveler.Core.Leveling;

public enum LevelingMode
{
    /// <summary>Slow, transparent leveling for music, video and games.</summary>
    Normal,

    /// <summary>
    /// Fast leveling for voice calls (Teams, Discord, Zoom...). Evens out loud and quiet
    /// speakers, but it acts on the app's whole audio stream, not on individual participants.
    /// </summary>
    VoiceChat,
}
