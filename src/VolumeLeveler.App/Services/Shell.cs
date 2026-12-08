using System.Diagnostics;

namespace VolumeLeveler.Services;

/// <summary>Opens web pages, settings pages and folders with the user's default handler.</summary>
internal static class Shell
{
    public static Action<string>? Log { get; set; }

    public static bool Open(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            Log?.Invoke($"Opening {target} failed: {ex.Message}");
            return false;
        }
    }
}
