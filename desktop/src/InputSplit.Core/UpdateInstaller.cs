// Applies a downloaded update package after the app exits: extracts the zip to a staging
// folder and writes a PowerShell script that waits for this process, copies the new files
// over the install folder and starts the new version.
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace InputSplit.Core;

public static class UpdateInstaller
{
    public static bool VerifyDigest(string packagePath, string expectedSha256)
    {
        try
        {
            if (!File.Exists(packagePath) || expectedSha256.Length != 64) return false;
            using var stream = File.OpenRead(packagePath);
            var digest = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            return string.Equals(digest, expectedSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    public static string Extract(string packagePath, string version)
    {
        var root = TempRoot;
        Directory.CreateDirectory(root);
        var staging = Path.Combine(root, "stage-" + Sanitize(version) + "-" + Guid.NewGuid().ToString("N")[..8]);
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        ZipFile.ExtractToDirectory(packagePath, staging);
        return staging;
    }

    public static string WriteApplyScript(string stagedDirectory, string installDirectory, string executablePath, int waitProcessId)
    {
        var root = TempRoot;
        Directory.CreateDirectory(root);
        var scriptPath = Path.Combine(root, $"apply-{Guid.NewGuid():N}.ps1");
        var script = """
            $ErrorActionPreference = 'SilentlyContinue'
            try { Wait-Process -Id __PID__ -Timeout 30 } catch { }
            Start-Sleep -Milliseconds 500
            $source = __STAGE__
            $dest = __INSTALL__
            & robocopy $source $dest /E /IS /IT /XF install.ps1 install.cmd /R:5 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
            if ($LASTEXITCODE -ge 8) { exit 1 }
            Remove-Item -LiteralPath $source -Recurse -Force
            Start-Process -FilePath __EXE__
            """;
        script = script
            .Replace("__PID__", waitProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__STAGE__", Quote(stagedDirectory), StringComparison.Ordinal)
            .Replace("__INSTALL__", Quote(installDirectory), StringComparison.Ordinal)
            .Replace("__EXE__", Quote(executablePath), StringComparison.Ordinal);
        File.WriteAllText(scriptPath, script, new UTF8Encoding(false));
        return scriptPath;
    }

    public static string Quote(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    private static string TempRoot => Path.Combine(Path.GetTempPath(), ProductInfo.Name + "-update");

    private static string Sanitize(string version)
    {
        var chars = version.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_').ToArray();
        return new string(chars);
    }
}
