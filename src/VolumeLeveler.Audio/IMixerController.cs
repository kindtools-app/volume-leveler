using VolumeLeveler.Core.Model;

namespace VolumeLeveler.Audio;

/// <summary>Thread-safe commands the UI can send to the mixer.</summary>
public interface IMixerController
{
    void SetManualVolume(string appKey, float volume);

    void SetMuted(string appKey, bool muted);

    void UpdateSettings(AppSettings settings);
}
