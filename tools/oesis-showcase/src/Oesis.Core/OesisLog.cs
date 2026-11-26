namespace Oesis.Core;

/// <summary>
/// A plain text log of what the SDK was asked and what it answered.
///
/// It is on by default. When the file reaches about 10 MB it is renamed to
/// "oesis-showcase.old.log" (replacing the previous one) and a new file is started, so the
/// log never uses more than about 20 MB. The licence and pass key are never written.
/// </summary>
public static class OesisLog
{
    private const long MaximumBytes = 10 * 1024 * 1024;
    private static readonly object Gate = new();

    /// <summary>The folder for this app's data on this machine: the log and the last scan.</summary>
    public static string DataFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OesisShowcase");

    public static string File => Path.Combine(DataFolder, "oesis-showcase.log");

    public static bool Enabled { get; set; } = true;

    /// <summary>
    /// Where the SDK writes its own debug log ("v4Debug"): one v4DebugInfo_*.log file per run.
    /// The SDK is told to log here in wa_api_setup, through "config_debug".
    /// </summary>
    public static string SdkDebugFolder => Path.Combine(DataFolder, "sdk-debug");

    /// <summary>Deletes the oldest SDK debug files until about 10 MB is left. Called before the SDK starts.</summary>
    public static void TrimSdkDebugLog()
    {
        try
        {
            Directory.CreateDirectory(SdkDebugFolder);
            long total = 0;
            foreach (FileInfo file in new DirectoryInfo(SdkDebugFolder).GetFiles("*.log").OrderByDescending(f => f.LastWriteTimeUtc))
            {
                total += file.Length;
                if (total > MaximumBytes) file.Delete();
            }
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            // A file still in use is left for next time.
        }
    }

    /// <summary>
    /// Whether the SDK writes its debug log. It is off by default, because it makes a scan
    /// noticeably slower: the SDK traces everything it does. Turn it on when OPSWAT support asks
    /// for the log. The choice is remembered in a small marker file and takes effect the next
    /// time the SDK starts.
    /// </summary>
    public static bool SdkDebugEnabled
    {
        get => Enabled && System.IO.File.Exists(SdkDebugOnMarker);
        set
        {
            try
            {
                Directory.CreateDirectory(DataFolder);
                if (value) System.IO.File.WriteAllText(SdkDebugOnMarker, "The SDK debug log is turned on. Delete this file to turn it off.");
                else System.IO.File.Delete(SdkDebugOnMarker);
            }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
            {
                Write($"The SDK debug log setting could not be saved: {problem.Message}");
            }
        }
    }

    private static string SdkDebugOnMarker => Path.Combine(DataFolder, "sdk-debug.on");

    /// <summary>
    /// What is in the SDK debug log folder. The SDK encrypts this log: it is for OPSWAT support
    /// to read, so the app lists the files instead of showing their contents.
    /// </summary>
    public static string DescribeSdkDebugLog()
    {
        try
        {
            FileInfo[] files = Directory.Exists(SdkDebugFolder)
                ? new DirectoryInfo(SdkDebugFolder).GetFiles("*.log").OrderByDescending(f => f.LastWriteTime).ToArray()
                : [];

            var text = new System.Text.StringBuilder();
            text.AppendLine("The SDK encrypts its debug log (v4Debug). It is written for OPSWAT support, who can decrypt it,");
            text.AppendLine("so it cannot be read or searched here. To get help with an SDK problem, send these files to OPSWAT.");
            text.AppendLine();
            text.AppendLine($"{files.Length} files, {files.Sum(f => f.Length) / 1024.0 / 1024.0:F1} MB, newest first:");
            text.AppendLine();
            foreach (FileInfo file in files)
                text.AppendLine($"{file.LastWriteTime:yyyy-MM-dd HH:mm:ss}  {file.Length / 1024.0 / 1024.0,6:F1} MB  {file.Name}");
            return text.ToString();
        }
        catch (IOException problem)
        {
            return $"The SDK debug log folder could not be read: {problem.Message}";
        }
    }

    /// <summary>The whole app log (it is at most about 10 MB).</summary>
    public static string ReadAll() => ReadTail(int.MaxValue);

    public static void Write(string message)
    {
        if (!Enabled) return;
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(DataFolder);
                var info = new FileInfo(File);
                if (info.Exists && info.Length > MaximumBytes)
                {
                    System.IO.File.Move(File, Path.Combine(DataFolder, "oesis-showcase.old.log"), overwrite: true);
                }
                System.IO.File.AppendAllText(File, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}{Environment.NewLine}");
            }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
            {
                // Logging must never stop the app.
            }
        }
    }

    /// <summary>Writes one SDK call: the method, the result, and the JSON both ways.</summary>
    public static void Write(OesisCall call)
    {
        const int limit = 4000; // long replies are cut; the full reply is in the app's SDK calls panel
        string response = call.ResponseJson.Length <= limit
            ? call.ResponseJson
            : call.ResponseJson[..limit] + $" ... ({call.ResponseJson.Length - limit:N0} more characters)";

        Write($"{call.Name} (method {call.Method})  return code {call.ReturnCode}  {call.Elapsed.TotalMilliseconds:F0} ms" +
              $"{Environment.NewLine}    request:  {OneLine(call.RequestJson)}" +
              $"{Environment.NewLine}    reply:    {OneLine(response)}");
    }

    /// <summary>The last part of the log, for showing in the app.</summary>
    public static string ReadTail(int maximumCharacters = 120_000)
    {
        lock (Gate)
        {
            try
            {
                if (!System.IO.File.Exists(File)) return "";
                using var stream = new FileStream(File, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                stream.Seek(-Math.Min(stream.Length, (long)maximumCharacters), SeekOrigin.End);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
            catch (IOException problem)
            {
                return $"The log could not be read: {problem.Message}";
            }
        }
    }

    private static string OneLine(string json) =>
        string.Join(' ', json.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
