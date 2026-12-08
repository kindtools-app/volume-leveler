using Microsoft.Win32;
using VolumeLeveler.Core.Localization;
using Windows.ApplicationModel;

namespace VolumeLeveler.Services;

/// <summary>"Start with Windows". <see cref="SetEnabled"/> throws <see cref="InvalidOperationException"/> with a message for the user.</summary>
public interface IStartupRegistration
{
    bool IsEnabled { get; }

    void SetEnabled(bool enabled);
}

/// <summary>Exe / portable build: the per-user Run key (no admin rights needed).</summary>
public sealed class RunKeyStartupRegistration(string executablePath) : IStartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "VolumeLeveler";
    public const string MinimizedArgument = "--minimized";

    public string CommandLine => $"\"{executablePath}\" {MinimizedArgument}";

    /// <summary>True when the Run entry exists and points to this executable.</summary>
    public bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
                return key?.GetValue(ValueName) is string value && value.Contains(executablePath, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                return false;
            }
        }
    }

    public void SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (enabled) key.SetValue(ValueName, CommandLine, RegistryValueKind.String);
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            throw new InvalidOperationException(Strings.Get("Error_Startup"), e);
        }
    }

    /// <summary>If the app was moved, re-points an existing entry at the current executable.</summary>
    public void RepairIfMoved()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue(ValueName) is string value && !value.Contains(executablePath, StringComparison.OrdinalIgnoreCase)
                && value.Contains("VolumeLeveler", StringComparison.OrdinalIgnoreCase))
            {
                key.SetValue(ValueName, CommandLine, RegistryValueKind.String);
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
        }
    }
}

/// <summary>
/// Store (MSIX) build: packaged apps can't use the Run key; they declare a <c>windows.startupTask</c> extension in the
/// manifest (TaskId <see cref="TaskId"/>) and switch it with <see cref="StartupTask"/>. The user can also turn it off in
/// Task Manager → Startup apps; then only the user can turn it back on there.
/// </summary>
public sealed class PackagedStartupRegistration : IStartupRegistration
{
    public const string TaskId = "VolumeLevelerStartup";

    public bool IsEnabled => GetTask()?.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;

    public void SetEnabled(bool enabled)
    {
        var task = GetTask() ?? throw new InvalidOperationException(Strings.Get("Startup_TaskMissing"));
        if (!enabled)
        {
            if (task.State == StartupTaskState.EnabledByPolicy) throw new InvalidOperationException(Strings.Get("Startup_ByPolicy"));
            task.Disable();
            return;
        }

        switch (task.State)
        {
            case StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy:
                return;
            case StartupTaskState.DisabledByUser:
                throw new InvalidOperationException(Strings.Get("Startup_DisabledByUser"));
            case StartupTaskState.DisabledByPolicy:
                throw new InvalidOperationException(Strings.Get("Startup_ByPolicy"));
        }

        var state = task.RequestEnableAsync().AsTask().GetAwaiter().GetResult();
        if (state is not (StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy))
            throw new InvalidOperationException(Strings.Get("Startup_DisabledByUser"));
    }

    private static StartupTask? GetTask()
    {
        try
        {
            return StartupTask.GetAsync(TaskId).AsTask().GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.COMException)
        {
            return null; // not packaged, or the manifest lacks the startup task
        }
    }
}

/// <summary>Demo mode: never touches the real startup entry.</summary>
public sealed class NoStartupRegistration : IStartupRegistration
{
    public bool IsEnabled { get; private set; }

    public void SetEnabled(bool enabled) => IsEnabled = enabled;
}
