using System.Runtime.InteropServices;

namespace VolumeLeveler.Services;

/// <summary>Whether the app runs from an MSIX package (the Microsoft Store build) or as a plain exe.</summary>
internal static partial class PackageInfo
{
    private const int AppModelErrorNoPackage = 15700;
    private const int ErrorInsufficientBuffer = 122;

    private static readonly Lazy<bool> Packaged = new(Detect);

    public static bool IsPackaged => Packaged.Value;

    /// <summary>
    /// True when Windows started the packaged app through its StartupTask (sign-in). A packaged startup task can't
    /// pass command-line arguments, so this replaces <c>--minimized</c> there.
    /// </summary>
    public static bool WasLaunchedByStartupTask()
    {
        if (!IsPackaged) return false;
        try
        {
            var args = Windows.ApplicationModel.AppInstance.GetActivatedEventArgs();
            return args?.Kind == Windows.ApplicationModel.Activation.ActivationKind.StartupTask;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool Detect()
    {
        int length = 0;
        int result = GetCurrentPackageFullName(ref length, IntPtr.Zero);
        return result != AppModelErrorNoPackage && (result == ErrorInsufficientBuffer || result == 0);
    }

    [LibraryImport("kernel32.dll")]
    private static partial int GetCurrentPackageFullName(ref int packageFullNameLength, IntPtr packageFullName);
}
