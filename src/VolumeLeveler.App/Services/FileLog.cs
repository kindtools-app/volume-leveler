using System.Globalization;
using System.Text;

namespace VolumeLeveler.Services;

/// <summary>Tiny thread-safe file logger with size-based rotation. Never throws.</summary>
public sealed class FileLog
{
    private const long MaxBytes = 1024 * 1024;
    private readonly object _gate = new();
    private readonly string _path;

    public FileLog(string path) => _path = path;

    public void Write(string message)
    {
        string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)
                      + " [" + Environment.CurrentManagedThreadId + "] " + message + Environment.NewLine;
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var info = new FileInfo(_path);
                if (info.Exists && info.Length > MaxBytes)
                    File.Move(_path, Path.ChangeExtension(_path, ".old.txt"), overwrite: true);
                File.AppendAllText(_path, line, Encoding.UTF8);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Logging must never take the app down.
            }
        }
#if DEBUG
        System.Diagnostics.Debug.Write(line);
#endif
    }
}
