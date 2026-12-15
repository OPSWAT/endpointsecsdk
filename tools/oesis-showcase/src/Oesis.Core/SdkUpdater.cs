using System.Diagnostics;
using System.Text.Json;

namespace Oesis.Core;

/// <summary>What a quick look at the download server said about one data package.</summary>
public sealed record UpdateCheck(
    string File,                   // "analog.zip" or "compliance.zip"
    bool Checked,                  // false when the server could not be asked
    bool Changed,                  // true when the file on the server is not the one that was downloaded
    long ServerBytes,
    long DownloadedBytes,
    DateTimeOffset? ServerModified,
    string Message);               // why it could not be checked, when it could not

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
/// Every download uses the token in eval-license/download_token.txt. The downloader never
/// prints the token or saves it in download_status.json. This class reads the token only to
/// ask the server for a file's size, never shows, logs or returns it, and drops any downloader
/// output line that could contain it.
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
    /// Asks the download server whether analog.zip has changed, without downloading it: an HTTP
    /// HEAD request (or, where the server refuses HEAD, a request for one byte) returns the file's
    /// size and date, which are compared with what the SDK downloader recorded in download_status.json. analog.zip is the data that changes most
    /// often (it is over 1 GB), so its size is a cheap sign that an update is worth fetching.
    ///
    /// The download link carries the download token. The link comes from download_status.json
    /// and the token from download_token.txt; they are joined in memory for this one request
    /// and never logged, shown or returned.
    /// </summary>
    public static Task<UpdateCheck> CheckAnalogAsync(SdkLocation sdk, CancellationToken cancel = default) =>
        CheckFileAsync(sdk, "analog.zip", cancel);

    /// <summary>The same check for any data package the downloader fetches: analog.zip or compliance.zip.</summary>
    public static async Task<UpdateCheck> CheckFileAsync(SdkLocation sdk, string file, CancellationToken cancel = default)
    {
        if (sdk.SdkRoot is not string root || !File.Exists(Path.Combine(root, "download_status.json")))
            return new UpdateCheck(file, false, false, 0, 0, null, "The SDK downloader has not been run from this folder, so there is nothing to compare with.");

        string link;
        long downloaded;
        try
        {
            // { "files": { "analog.zip": { "size": 1167809388, "url": "https://...", "server_last_modified": "..." } } }
            using JsonDocument status = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "download_status.json")));
            JsonElement entry = status.RootElement.GetProperty("files").GetProperty(file);
            link = entry.GetProperty("url").GetString() ?? "";
            downloaded = entry.GetProperty("size").GetInt64();
        }
        catch (Exception problem) when (problem is JsonException or KeyNotFoundException or InvalidOperationException or IOException)
        {
            return new UpdateCheck(file, false, false, 0, 0, null, $"download_status.json has no record of {file}.");
        }
        // The downloader saves the link without the token, so the token is added here from
        // download_token.txt, in memory, for this one request. (A status file written by an
        // older downloader still has it in the link.)
        if (!link.Contains("token=", StringComparison.OrdinalIgnoreCase))
        {
            string tokenFile = Path.Combine(sdk.LicenseDirectory, "download_token.txt");
            string token = "";
            try { if (File.Exists(tokenFile)) token = File.ReadAllText(tokenFile).Trim(); }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException) { }
            if (link.Length == 0 || token.Length == 0)
                return new UpdateCheck(file, false, false, 0, downloaded, null,
                    $"download_token.txt was not found in {sdk.LicenseDirectory}, so the server cannot be asked about {file}.");
            link += (link.Contains('?') ? "&" : "?") + "token=" + Uri.EscapeDataString(token);
        }

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("oesis-explorer/1.0"); // some servers refuse a request with no User-Agent
            using var head = new HttpRequestMessage(HttpMethod.Head, link);
            HttpResponseMessage reply = await http.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, cancel);

            // Some download servers refuse HEAD (405 Method Not Allowed). Asking for the first
            // byte only gets the same facts: the reply's Content-Range is "bytes 0-0/<total size>".
            // Only the headers are read, so nothing more is downloaded even if the range is ignored.
            if (reply.StatusCode is System.Net.HttpStatusCode.MethodNotAllowed or System.Net.HttpStatusCode.NotImplemented)
            {
                reply.Dispose();
                using var firstByte = new HttpRequestMessage(HttpMethod.Get, link);
                firstByte.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 0);
                reply = await http.SendAsync(firstByte, HttpCompletionOption.ResponseHeadersRead, cancel);
            }

            using (reply)
            {
                if (!reply.IsSuccessStatusCode)
                {
                    // The server explains a refusal in a small JSON reply: { "error": "403", "desc": "..." }
                    string reason = "";
                    try
                    {
                        using JsonDocument explained = JsonDocument.Parse(await reply.Content.ReadAsStringAsync(cancel));
                        if (explained.RootElement.TryGetProperty("desc", out JsonElement text)) reason = ": " + text.GetString();
                    }
                    catch (JsonException) { }
                    return new UpdateCheck(file, false, false, 0, downloaded, null,
                        $"The download server refused {file} with {(int)reply.StatusCode} ({reply.StatusCode}){reason}.");
                }

                long? onServer = reply.Content.Headers.ContentRange?.Length ?? reply.Content.Headers.ContentLength;
                if (onServer is not long size)
                    return new UpdateCheck(file, false, false, 0, downloaded, null, $"The download server did not say how large {file} is.");

                return new UpdateCheck(file, true, size != downloaded, size, downloaded, reply.Content.Headers.LastModified, "");
            }
        }
        catch (Exception problem) when (problem is HttpRequestException or TaskCanceledException)
        {
            // The exception text is not passed on: it can name the address that was asked.
            return new UpdateCheck(file, false, false, 0, downloaded, null, "The download server could not be reached.");
        }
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
