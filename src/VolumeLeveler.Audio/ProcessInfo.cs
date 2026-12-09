using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using VolumeLeveler.Audio.Interop;

namespace VolumeLeveler.Audio;

/// <summary>Process helpers: Unicode-safe image paths, friendly names and liveness handles.</summary>
public static class ProcessInfo
{
    private static readonly ConcurrentDictionary<string, string> FriendlyNameCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Full image path via QueryFullProcessImageNameW (works for most elevated processes too).</summary>
    public static string? TryGetExecutablePath(int pid)
    {
        if (pid <= 0) return null;
        IntPtr h = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var buffer = new char[32768];
            uint size = (uint)buffer.Length;
            return NativeMethods.QueryFullProcessImageName(h, 0, buffer, ref size) && size > 0
                ? new string(buffer, 0, (int)size)
                : null;
        }
        finally
        {
            NativeMethods.CloseHandle(h);
        }
    }

    public static string? TryGetProcessName(int pid)
    {
        if (pid <= 0) return null;
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>Opens a handle that lets us check later whether this exact process is still running.</summary>
    public static SafeProcessHandle? TryOpenForLiveness(int pid)
    {
        if (pid <= 0) return null;
        IntPtr h = NativeMethods.OpenProcess(NativeMethods.SYNCHRONIZE | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (h == IntPtr.Zero)
            h = NativeMethods.OpenProcess(NativeMethods.SYNCHRONIZE, false, (uint)pid);
        return h == IntPtr.Zero ? null : new SafeProcessHandle(h, ownsHandle: true);
    }

    public static bool IsAlive(SafeProcessHandle handle)
    {
        bool added = false;
        try
        {
            handle.DangerousAddRef(ref added);
            return NativeMethods.WaitForSingleObject(handle.DangerousGetHandle(), 0) == NativeMethods.WAIT_TIMEOUT;
        }
        finally
        {
            if (added) handle.DangerousRelease();
        }
    }

    /// <summary>FileDescription from the version resource, else the file name without extension.</summary>
    public static string FriendlyNameForExecutable(string path) =>
        FriendlyNameCache.GetOrAdd(path, static p =>
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(p);
                if (!string.IsNullOrWhiteSpace(info.FileDescription)) return info.FileDescription.Trim();
                if (!string.IsNullOrWhiteSpace(info.ProductName)) return info.ProductName.Trim();
            }
            catch (Exception e) when (e is FileNotFoundException or UnauthorizedAccessException or IOException or ArgumentException)
            {
            }
            return Path.GetFileNameWithoutExtension(p);
        });

    /// <summary>
    /// Resolves "@%SystemRoot%\System32\AudioSrv.Dll,-202" style resource strings. Any app can give its session such
    /// a name, so only resources of Windows itself, of packages ("@{…}") or from the app's own folder are loaded.
    /// </summary>
    public static string? ResolveIndirectString(string? value, string? executablePath = null)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!value.StartsWith('@')) return value;
        if (!IsTrustedResource(value[1..], executablePath)) return null;
        var buffer = new char[1024];
        int hr = NativeMethods.SHLoadIndirectString(value, buffer, (uint)buffer.Length, IntPtr.Zero);
        if (hr != 0) return null;
        int len = Array.IndexOf(buffer, '\0');
        string s = new(buffer, 0, len < 0 ? buffer.Length : len);
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    private static bool IsTrustedResource(string reference, string? executablePath)
    {
        if (reference.StartsWith('{')) return true; // package resource (ms-resource), resolved by Windows from the package
        string file = Environment.ExpandEnvironmentVariables(reference.Split(',')[0].Trim().Trim('"'));
        if (file.Length == 0 || file.Contains("..", StringComparison.Ordinal)) return false;
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (windows.Length > 0 && file.StartsWith(windows.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        string? appDir = string.IsNullOrEmpty(executablePath) ? null : Path.GetDirectoryName(executablePath);
        return appDir is not null && file.StartsWith(appDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }

    internal static string? TakeCoTaskString(IntPtr p)
    {
        if (p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUni(p); }
        finally { Marshal.FreeCoTaskMem(p); }
    }
}
