using Kindtools.Common.Updates;
using VolumeLeveler.Core.Model;

namespace VolumeLeveler.Services;

/// <summary>The update check's state, kept in <see cref="AppSettings"/> (saved like every other setting).</summary>
internal sealed class SettingsUpdateState(Func<AppSettings> settings, Action<Func<AppSettings, AppSettings>> update) : IUpdateCheckState
{
    public bool CheckForUpdates => settings().CheckForUpdates;

    public DateTimeOffset? LastUpdateCheck => settings().LastUpdateCheck;

    public string? SkippedVersion => settings().SkippedVersion;

    public void MarkChecked(DateTimeOffset checkedAt) => update(s => s with { LastUpdateCheck = checkedAt });

    public void Skip(string version) => update(s => s with { SkippedVersion = version });
}
