using System.Runtime.InteropServices;

namespace Oesis.Core;

/// <summary>
/// Where the OESIS SDK and the licence files are on this machine.
///
/// The repository's SDK downloader (get-started.bat / sdk-downloader) produces:
///
///   &lt;repo&gt;/OPSWAT-SDK/client/windows/{x64,win32,arm64}/
///   &lt;repo&gt;/OPSWAT-SDK/client/linux/{x64,x86,arm64}/
///   &lt;repo&gt;/OPSWAT-SDK/client/mac/
///   &lt;repo&gt;/eval-license/{license.cfg,pass_key.txt}
///
/// The repository root is the folder that contains the marker file "sdkroot".
///
/// A downloaded binary can instead have the SDK client files in a folder "sdk" next to the
/// app and the two licence files in a folder "license" next to the app. Or set OESIS_SDK_DIR
/// and OESIS_LICENSE_DIR to use any other folders.
/// </summary>
public sealed record SdkLocation(string SdkDirectory, string LicenseDirectory)
{
    public string LibraryPath => Path.Combine(SdkDirectory, LibraryFileName);
    public string LicenseFile => Path.Combine(LicenseDirectory, "license.cfg");
    public string PassKeyFile => Path.Combine(LicenseDirectory, "pass_key.txt");

    /// <summary>A data file shipped next to the SDK library, e.g. v2mod.dat.</summary>
    public string DataFile(string name) => Path.Combine(SdkDirectory, name);

    /// <summary>
    /// The driver and firmware catalogue, or null if it has not been downloaded. It is not part
    /// of the client folder: the SDK downloader puts it in OPSWAT-SDK/extract/analog/client.
    /// </summary>
    public string? DriverDatabaseFile
    {
        get
        {
            const string name = "patch_driver_firmware.dat";
            if (File.Exists(DataFile(name))) return DataFile(name);

            for (var folder = new DirectoryInfo(SdkDirectory); folder is not null; folder = folder.Parent)
            {
                string candidate = Path.Combine(folder.FullName, "extract", "analog", "client", name);
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }
    }

    /// <summary>
    /// The folder of catalogue JSON files (products.json and others), or null if it has not
    /// been downloaded. The SDK downloader puts it in OPSWAT-SDK/extract/analog/server.
    /// </summary>
    public string? CatalogDirectory
    {
        get
        {
            for (var folder = new DirectoryInfo(SdkDirectory); folder is not null; folder = folder.Parent)
            {
                string candidate = Path.Combine(folder.FullName, "extract", "analog", "server");
                if (File.Exists(Path.Combine(candidate, "products.json"))) return candidate;
            }
            return null;
        }
    }

    /// <summary>
    /// The support chart (moby.json): every product the SDK supports on every platform, or
    /// null if it has not been downloaded. Each platform's copy lists all three platforms.
    /// </summary>
    public string? SupportChartFile
    {
        get
        {
            for (var folder = new DirectoryInfo(SdkDirectory); folder is not null; folder = folder.Parent)
            {
                foreach (string platform in new[] { "windows", "mac", "linux" })
                {
                    string candidate = Path.Combine(folder.FullName, "extract", "compliance", platform, "docs", "moby", "moby.json");
                    if (File.Exists(candidate)) return candidate;
                }
            }
            return null;
        }
    }

    /// <summary>
    /// The detailed support charts (raw_json.js), one per platform, where they have been
    /// downloaded. They say, for each product and method, whether Administrator is required.
    /// </summary>
    public IReadOnlyList<string> SupportChartDetailFiles
    {
        get
        {
            if (PackageRoot is not string root) return [];
            return new[] { "windows", "mac", "linux" }
                .Select(platform => Path.Combine(root, "extract", platform, "docs", "support_charts", "raw_json.js"))
                .Where(file => { try { return File.Exists(file); } catch (UnauthorizedAccessException) { return false; } })
                .ToArray();
        }
    }

    /// <summary>
    /// The SDK documentation's list of every method for this platform, or null if the
    /// documentation has not been downloaded.
    /// </summary>
    public string? MethodReferenceFile
    {
        get
        {
            // This platform's own list first; another platform's is close and better than none.
            string own = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "mac" : "linux";
            string[] platforms = [own, .. new[] { "windows", "mac", "linux" }.Where(p => p != own)];
            for (var folder = new DirectoryInfo(SdkDirectory); folder is not null; folder = folder.Parent)
            {
                foreach (string platform in platforms)
                {
                    string candidate = Path.Combine(folder.FullName, "extract", platform, "docs", "html", "data", "auto_methods.js");
                    if (File.Exists(candidate)) return candidate;
                }
            }
            return null;
        }
    }

    /// <summary>The folder that holds "extract" and "client" (normally OPSWAT-SDK), or null.</summary>
    public string? PackageRoot
    {
        get
        {
            for (var folder = new DirectoryInfo(SdkDirectory); folder is not null; folder = folder.Parent)
            {
                if (Directory.Exists(Path.Combine(folder.FullName, "extract"))) return folder.FullName;
            }
            return null;
        }
    }

    /// <summary>
    /// The OPSWAT-SDK folder the SDK downloader manages (it holds download_status.json), or
    /// null when the SDK was put in place some other way.
    /// </summary>
    public string? SdkRoot
    {
        get
        {
            for (var folder = new DirectoryInfo(SdkDirectory); folder is not null; folder = folder.Parent)
            {
                if (File.Exists(Path.Combine(folder.FullName, "download_status.json"))) return folder.FullName;
            }
            return null;
        }
    }

    public static string LibraryFileName =>
        OperatingSystem.IsWindows() ? "libwaapi.dll" :
        OperatingSystem.IsMacOS() ? "libwaapi.dylib" : "libwaapi.so";

    /// <summary>Finds the SDK, or throws an exception that says what to do about it.</summary>
    public static SdkLocation Find()
    {
        // 1. Environment variables, when set.
        string? sdk = Environment.GetEnvironmentVariable("OESIS_SDK_DIR");
        string? license = Environment.GetEnvironmentVariable("OESIS_LICENSE_DIR");

        // 2. Folders next to the app, for a downloaded binary: "sdk" and "license".
        string beside = AppContext.BaseDirectory;
        if (sdk is null && File.Exists(Path.Combine(beside, "sdk", LibraryFileName))) sdk = Path.Combine(beside, "sdk");
        if (license is null && File.Exists(Path.Combine(beside, "license", "license.cfg"))) license = Path.Combine(beside, "license");

        // 3. The layout the SDK downloader produces, under the folder that holds "sdkroot":
        //    the repository, or an unzipped OESIS Explorer package.
        string? root = FindRepositoryRoot();
        if (root is not null)
        {
            sdk ??= Path.Combine(root, "OPSWAT-SDK", "client", PlatformFolder());
            license ??= Path.Combine(root, "eval-license");
        }
        else
        {
            sdk ??= Path.Combine(beside, "sdk");
            license ??= Path.Combine(beside, "license");
        }

        var location = new SdkLocation(sdk, license);

        // Name every file that is missing and the folder it belongs in, in one message.
        var missing = new List<string>();
        if (!File.Exists(location.LicenseFile)) missing.Add($"license.cfg belongs in {location.LicenseDirectory}");
        if (!File.Exists(location.PassKeyFile)) missing.Add($"pass_key.txt belongs in {location.LicenseDirectory}");
        bool noSdk = !File.Exists(location.LibraryPath);
        if (noSdk) missing.Add($"{LibraryFileName} and the other OESIS SDK files belong in {location.SdkDirectory}");
        if (missing.Count == 0) return location;

        string how = "";
        if (noSdk && root is not null)
        {
            // The downloader needs the token; say so when that file is missing too.
            string token = Path.Combine(location.LicenseDirectory, "download_token.txt");
            string run = OperatingSystem.IsWindows()
                ? $"run get-started.bat in {root}"
                : $"run python3 main.py in {Path.Combine(root, "sdk-downloader", "script", "src")}";
            how = $" To download the SDK and the offline catalog: {(File.Exists(token) ? "" : $"put download_token.txt in {location.LicenseDirectory}, then ")}" +
                  $"{run}. It puts them in {Path.Combine(root, "OPSWAT-SDK")}.";
        }
        else if (noSdk)
        {
            how = " Copy the SDK client files for this platform into that folder, or set OESIS_SDK_DIR and OESIS_LICENSE_DIR to folders elsewhere.";
        }

        throw new OesisException(
            $"Setup is not finished. Missing: {string.Join("; ", missing)}.{how} " +
            "license.cfg, pass_key.txt and download_token.txt come in your evaluation package; contact oem@opswat.com for one. " +
            "Then choose Scan again.");
    }

    private static string? FindRepositoryRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (var folder = new DirectoryInfo(start); folder is not null; folder = folder.Parent)
            {
                if (File.Exists(Path.Combine(folder.FullName, "sdkroot"))) return folder.FullName;
            }
        }
        return null;
    }

    private static string PlatformFolder()
    {
        Architecture cpu = RuntimeInformation.ProcessArchitecture;

        if (OperatingSystem.IsMacOS()) return "mac"; // one universal build, no CPU subfolder

        if (OperatingSystem.IsWindows())
            return Path.Combine("windows", cpu switch
            {
                Architecture.X64 => "x64",
                Architecture.X86 => "win32",
                Architecture.Arm64 => "arm64",
                _ => throw new OesisException($"Unsupported CPU architecture: {cpu}"),
            });

        return Path.Combine("linux", cpu switch
        {
            Architecture.X64 => "x64",
            Architecture.X86 => "x86",
            Architecture.Arm64 => "arm64",
            _ => throw new OesisException($"Unsupported CPU architecture: {cpu}"),
        });
    }
}
