// Atomic JSON writes and corrupt-file quarantine shared by the desktop stores.
//
// A fixed "name.tmp" path collides when the Electron and WPF shells write the same
// %APPDATA%\inputsplit file at once; a per-process/unique temp avoids that. Quarantine is
// only for files that failed to parse or had the wrong shape - an access or sharing error
// must not move a healthy file the other shell is using.
using System.Text;

namespace InputSplit.Core;

internal static class StoreFiles
{
    public static async Task WriteAtomicAsync(string path, string content, CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(temp, content, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    public static void Quarantine(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            var backup = $"{path}.corrupt-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss-fff}";
            File.Move(path, backup, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }
    }
}
