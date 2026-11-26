using System.Diagnostics;

namespace Oesis.Core;

/// <summary>
/// Updates the SDK binaries and data files to the latest release.
///
/// The update itself is done by this repository's SDK downloader (sdk-downloader/script),
/// the same one get-started.bat runs, so there is one implementation to maintain. It:
///
///   1. downloads OesisPackageLinks.xml, which lists the latest SDK release per platform
///   2. downloads the release archives that changed, plus analog.zip and compliance.zip
///      (analog.zip holds the catalogue and the data files: v2mod.dat, patch.dat, ...)
///   3. extracts them and copies the client files into OPSWAT-SDK/client
///
/// Every download uses the token in eval-license/download_token.txt. This class never reads
/// the token, and it drops any output line that could contain it.
///
/// Dispose the OesisClient first: the SDK libraries cannot be replaced while they are loaded.
/// </summary>
public static class SdkUpdater
{
    /// <summary>The downloader script, or null when the app is not running from the repository.</summary>
    public static string? FindDownloader(SdkLocation sdk)
    {
        for (var folder = new DirectoryInfo(sdk.SdkDirectory); folder is not null; folder = folder.Parent)
        {
            string script = Path.Combine(folder.FullName, "sdk-downloader", "script", "src", "main.py");
            if (File.Exists(script)) return script;
        }
        return null;
    }

    /// <summary>
    /// Runs the downloader and reports each line it prints. Returns true when it succeeded.
    /// Needs Python 3 with the "requests" package, which get-started.bat installs.
    /// </summary>
    public static async Task<bool> RunAsync(string script, Action<string> progress)
    {
        var start = new ProcessStartInfo
        {
            FileName = OperatingSystem.IsWindows() ? "py" : "python3",
            WorkingDirectory = Path.GetDirectoryName(script)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (OperatingSystem.IsWindows()) start.ArgumentList.Add("-3");
        start.ArgumentList.Add("-u"); // unbuffered, so progress arrives line by line
        start.ArgumentList.Add(Path.GetFileName(script));

        using var process = new Process { StartInfo = start };
        void Forward(object _, DataReceivedEventArgs line)
        {
            // Download URLs carry the token, so a line that mentions one is never shown or logged.
            if (!string.IsNullOrWhiteSpace(line.Data) && !line.Data.Contains("token", StringComparison.OrdinalIgnoreCase))
                progress(line.Data.Trim());
        }
        process.OutputDataReceived += Forward;
        process.ErrorDataReceived += Forward;

        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new OesisException("Python 3 was not found. Run get-started.bat once to install it, then try again.");
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        await process.WaitForExitAsync();
        return process.ExitCode == 0;
    }
}
