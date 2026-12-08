using VolumeLeveler.Core.Leveling;

namespace VolumeLeveler.Core.Model;

/// <summary>Sensible defaults for apps the user has not configured yet.</summary>
public static class DefaultRules
{
    /// <summary>Executable names of well-known voice/video-call apps (get Voice chat mode by default).</summary>
    public static readonly IReadOnlySet<string> VoiceChatExecutables = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Discord.exe", "DiscordPTB.exe", "DiscordCanary.exe",
        "Teams.exe", "ms-teams.exe", "msteams.exe",
        "Zoom.exe", "CptHost.exe",
        "Slack.exe", "Skype.exe", "SkypeApp.exe",
        "Mumble.exe", "ts3client_win64.exe", "ts3client_win32.exe", "TeamSpeak.exe",
        "WhatsApp.exe", "Signal.exe", "Telegram.exe", "Viber.exe",
        "CiscoCollabHost.exe", "atmgr.exe", "webexmta.exe",
        "Element.exe", "Guilded.exe", "RingCentral.exe", "g2mcomm.exe", "Jitsi Meet.exe",
    };

    public static bool IsVoiceChatApp(string appKey) =>
        !AppKeys.IsPseudoKey(appKey) && VoiceChatExecutables.Contains(AppKeys.FileNameOf(appKey));

    public static AppRule For(string appKey, string? displayName, bool levelNewApps)
    {
        bool system = appKey == AppKeys.SystemSounds;
        return new AppRule
        {
            AppKey = appKey,
            DisplayName = displayName,
            // Short notification sounds are not worth leveling; the user can still opt in.
            LevelingEnabled = levelNewApps && !system,
            Mode = IsVoiceChatApp(appKey) ? LevelingMode.VoiceChat : LevelingMode.Normal,
        };
    }
}
