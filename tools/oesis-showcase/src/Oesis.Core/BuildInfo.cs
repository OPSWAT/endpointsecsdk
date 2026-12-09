using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Oesis.Core;

/// <summary>One part of the SDK on this machine and which build of it is installed.</summary>
public sealed record BuildComponent(string Name, string Build, string Published, string Downloaded);

/// <summary>The SDK builds and data on this machine, and when updates were last checked for.</summary>
public sealed record BuildInfo(IReadOnlyList<BuildComponent> Components, string LastChecked)
{
    /// <summary>This machine's time zone as shown next to times, e.g. "UTC-07:00 (Mountain Standard Time)".</summary>
    public static string LocalZone
    {
        get
        {
            TimeSpan offset = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);
            string sign = offset < TimeSpan.Zero ? "-" : "+";
            string name = TimeZoneInfo.Local.IsDaylightSavingTime(DateTime.Now) ? TimeZoneInfo.Local.DaylightName : TimeZoneInfo.Local.StandardName;
            return $"UTC{sign}{offset.Duration():hh\\:mm} ({name})";
        }
    }

    /// <summary>
    /// When the compliance data, which holds the support chart, was built, in local time.
    /// moby.json's own "timestamp" has no time zone, so the package header's time is used.
    /// </summary>
    public static string SupportChartPublished(SdkLocation sdk) =>
        sdk.PackageRoot is string root && HeaderTime(Path.Combine(root, "extract", "compliance", "header.json")) is { } time
            ? time.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
            : "";

    /// <summary>
    /// Reads the build numbers without calling the SDK:
    ///
    ///   OPSWAT-SDK/download_status.json   what the SDK downloader fetched, and when it last ran
    ///   extract/<platform>/build_notes_*  the SDK build unpacked for each of Windows, macOS and Linux
    ///   extract/analog/header.json        when the analog data (catalogue, v2mod.dat, patch.dat) was built
    ///   extract/compliance/header.json    when the compliance data (support chart) was built
    ///   libwaapi                          the version of the engine file that is actually loaded
    ///
    /// Times are shown in this machine's local time, or in GMT when useLocalTime is false.
    /// </summary>
    public static BuildInfo Read(SdkLocation sdk, bool useLocalTime = true)
    {
        string Show(DateTimeOffset? time) => time is not { } t ? "" :
            useLocalTime ? t.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : t.ToUniversalTime().ToString("yyyy-MM-dd HH:mm") + " GMT";

        var components = new List<BuildComponent>();
        string lastChecked = "Never: the SDK downloader has not been run from this folder";

        // The engine file this app loads.
        string engine = OperatingSystem.IsWindows()
            ? FileVersionInfo.GetVersionInfo(sdk.LibraryPath).FileVersion ?? "unknown"
            : "see the SDK package below";
        components.Add(new BuildComponent(
            $"Engine in use ({SdkLocation.LibraryFileName})", engine, "", Show(File.GetLastWriteTime(sdk.LibraryPath))));

        // What the SDK downloader recorded, when it was used: the package names and their dates.
        JsonProperty[] downloads = [];
        JsonDocument? status = null;
        if (sdk.SdkRoot is string managed)
        {
            // { "generated_at": "...", "files": { "windows/OESIS_V4_4_3_6960_0r_X.zip": { "server_last_modified", "updated_at" }, ... } }
            status = JsonDocument.Parse(File.ReadAllText(Path.Combine(managed, "download_status.json")));
            lastChecked = Show(Time(Text(status.RootElement, "generated_at")));
            downloads = status.RootElement.GetProperty("files").EnumerateObject().ToArray();
        }

        // Every platform's SDK build, whichever platform this app is running on.
        string? root = sdk.PackageRoot;
        foreach (var (platform, label) in new[] { ("windows", "Windows"), ("mac", "macOS"), ("linux", "Linux") })
        {
            JsonProperty? download = downloads
                .Where(f => f.Name.StartsWith(platform + "/", StringComparison.Ordinal))
                .OrderBy(f => Text(f.Value, "updated_at"))
                .Cast<JsonProperty?>()
                .LastOrDefault();

            // The build that is unpacked on disk: each SDK package leaves a build_notes_<version> file.
            string? notes = root is null || !Directory.Exists(Path.Combine(root, "extract", platform)) ? null :
                Directory.GetFiles(Path.Combine(root, "extract", platform), "build_notes_*")
                    .OrderBy(file => VersionKey(BuildNumber(file + "_")))
                    .LastOrDefault();

            if (download is null && notes is null)
            {
                components.Add(new BuildComponent($"SDK for {label}", "not on this machine", "", ""));
                continue;
            }

            components.Add(new BuildComponent(
                $"SDK for {label}",
                notes is not null ? BuildNumber(notes + "_") : BuildNumber(download!.Value.Name),
                download is { } d1 ? Show(Time(Text(d1.Value, "server_last_modified"))) : "",
                download is { } d2 ? Show(Time(Text(d2.Value, "updated_at"))) : notes is not null ? Show(File.GetLastWriteTime(notes)) : ""));
        }

        if (root is not null)
        {
            foreach (var (archive, label, header) in new[]
                     {
                         ("analog.zip", "Analog data (analog.zip)", Path.Combine(root, "extract", "analog", "header.json")),
                         ("compliance.zip", "Compliance data (compliance.zip)", Path.Combine(root, "extract", "compliance", "header.json")),
                     })
            {
                JsonProperty? entry = downloads.Where(f => f.Name == archive).Cast<JsonProperty?>().FirstOrDefault();
                DateTimeOffset? built = HeaderTime(header);
                components.Add(new BuildComponent(
                    label,
                    built is null ? "not on this machine" : "built " + Show(built),
                    entry is { } e ? Show(Time(Text(e.Value, "server_last_modified"))) : "",
                    entry is { } d ? Show(Time(Text(d.Value, "updated_at"))) : File.Exists(header) ? Show(File.GetLastWriteTime(header)) : ""));
            }
        }
        status?.Dispose();

        // macOS and Linux libraries carry no version resource: the engine in use is the build of
        // this platform's SDK package, found above.
        if (!OperatingSystem.IsWindows())
        {
            string platform = OperatingSystem.IsMacOS() ? "macOS" : "Linux";
            string build = components.FirstOrDefault(c => c.Name == $"SDK for {platform}")?.Build ?? "";
            components[0] = components[0] with { Build = build is "" or "not on this machine" ? "not recorded" : build };
        }

        // The data files the engine reads, with the date each was written here.
        foreach (string data in new[] { "v2mod.dat", "patch.dat", "patch_mac.dat", "patch_linux.dat", "wuov2.dat", "mav.dat", "liv.dat" })
        {
            string path = sdk.DataFile(data);
            if (File.Exists(path))
                components.Add(new BuildComponent(
                    $"Data file {data}", $"{new FileInfo(path).Length / 1024.0 / 1024.0:F1} MB", "", Show(File.GetLastWriteTime(path))));
        }

        return new BuildInfo(components, lastChecked);
    }

    // "windows/OESIS_V4_4_3_6960_0r_0D9NLC.zip" -> "4.3.6960.0"
    private static string BuildNumber(string fileName)
    {
        Match match = Regex.Match(fileName, @"_(\d+)_(\d+)_(\d+)_(\d+)r?_");
        return match.Success ? string.Join('.', match.Groups.Cast<Group>().Skip(1).Select(g => g.Value)) : Path.GetFileName(fileName);
    }

    // "4.3.6960.0" -> a value that sorts by number, so 4.3.10000.0 comes after 4.3.9999.0.
    private static string VersionKey(string build) =>
        string.Join('.', build.Split('.').Select(part => part.PadLeft(8, '0')));

    // header.json: { "oesis": [ { "header": { "time": "2026-11-26 04:18:57 +0700" } } ] }
    private static DateTimeOffset? HeaderTime(string headerFile)
    {
        try
        {
            using JsonDocument header = JsonDocument.Parse(File.ReadAllText(headerFile));
            return Time(Text(header.RootElement.GetProperty("oesis")[0].GetProperty("header"), "time"));
        }
        catch (Exception problem) when (problem is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    // Reads "2026-11-25T15:01:12" (local), "Wed, 25 Nov 2026 07:14:14 GMT" and "2026-11-26 04:18:57 +0700".
    private static DateTimeOffset? Time(string text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out DateTimeOffset time) ? time : null;

    private static string Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement value) ? value.ToString() : "";
}
