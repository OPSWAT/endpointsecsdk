using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Oesis.Core;

/// <summary>The newest installer the SDK knows for a product.</summary>
public sealed record LatestInstaller(
    int Signature,
    int PatchId,
    string Title,
    string Version,
    string ReleaseDate,
    string Architecture,
    string FileType,
    string Url,
    IReadOnlyList<string> Sha256)
{
    public string FirstSha256 => Sha256.FirstOrDefault() ?? "";
}

/// <summary>The outcome of installing a patch.</summary>
public sealed record InstallResult(bool Succeeded, string Message);

/// <summary>
/// OESIS Patch Management: what is the latest version of a product, where to get it,
/// and how to install it. Works offline from the patch data file that ships with the SDK.
///
/// Patching a product is three steps:
///   1. GetLatestInstaller  - the SDK says which file to download and its SHA-256
///   2. DownloadAsync       - your code downloads the file and checks the SHA-256
///   3. Install             - the SDK runs the installer silently (needs administrator rights)
/// </summary>
public static class Patching
{
    /// <summary>Method 50302 - LoadPatchDatabase. Load the patch data file once before asking for installers.</summary>
    public static bool LoadPatchDatabase(this OesisClient oesis)
    {
        // The patch data file is specific to the operating system.
        string patchFile = OperatingSystem.IsWindows() ? "patch.dat"
            : OperatingSystem.IsMacOS() ? "patch_mac.dat" : "patch_linux.dat";
        string checksumFile = OperatingSystem.IsMacOS() ? "ap_checksum_mac.dat" : "ap_checksum.dat";

        OesisCall call = oesis.Invoke(50302, "LoadPatchDatabase", new JsonObject
        {
            ["dat_input_source_file"] = oesis.Sdk.DataFile(patchFile),
            ["dat_input_checksum_file"] = oesis.Sdk.DataFile(checksumFile),
        });
        return call.Succeeded;
    }

    /// <summary>
    /// Method 50300 - GetLatestInstaller. Details of the newest installer for one product,
    /// or null when the SDK has no patch for it. Nothing is downloaded.
    /// </summary>
    public static LatestInstaller? GetLatestInstaller(this OesisClient oesis, int signature) =>
        oesis.GetLatestInstaller(signature, out _);

    /// <summary>The same, also returning the SDK's reply exactly as it came back.</summary>
    public static LatestInstaller? GetLatestInstaller(this OesisClient oesis, int signature, out string json)
    {
        OesisCall call = oesis.Invoke(50300, "GetLatestInstaller", new JsonObject
        {
            ["signature"] = signature,
            ["download"] = 0,
        });
        json = call.ResponseJson;
        if (!call.Succeeded || call.Result is not JsonNode result) return null;

        return new LatestInstaller(
            Signature: signature,
            PatchId: int.TryParse(result["patch_id"]?.ToString(), out int id) ? id : 0,
            Title: Text(result["title"]),
            Version: Text(result["minimum_version"]),
            ReleaseDate: Text(result["release_date"]),
            Architecture: Text(result["architecture"]),
            FileType: Text(result["file_type"]),
            Url: Text(result["url"]),
            Sha256: (result["expected_sha256"] as JsonArray)?.Select(Text).ToArray() ?? []);
    }

    /// <summary>
    /// Downloads the installer to <paramref name="folder"/> and checks it against the SHA-256
    /// from the SDK. Returns the file path. The file is deleted and an exception is thrown if
    /// the hash does not match: never run an installer that fails this check.
    /// </summary>
    public static Task<string> DownloadAsync(LatestInstaller installer, string folder) =>
        DownloadVerifiedAsync(installer.Url, installer.Sha256, folder);

    /// <summary>Downloads a file and checks its SHA-256 against the values the SDK gave for it.</summary>
    public static async Task<string> DownloadVerifiedAsync(string url, IReadOnlyList<string> sha256, string folder)
    {
        if (sha256.Count == 0 || sha256.All(string.IsNullOrWhiteSpace))
            throw new OesisException("The SDK gave no SHA-256 for this installer, so it cannot be verified.");

        Directory.CreateDirectory(folder);
        var address = new Uri(url);
        string file = Path.Combine(folder, Path.GetFileName(address.LocalPath));

        using (var http = new HttpClient())
        await using (Stream download = await http.GetStreamAsync(address))
        await using (FileStream target = File.Create(file))
        {
            await download.CopyToAsync(target);
        }

        string actual;
        await using (FileStream written = File.OpenRead(file))
        {
            actual = Convert.ToHexString(await SHA256.HashDataAsync(written));
        }

        if (!sha256.Contains(actual, StringComparer.OrdinalIgnoreCase))
        {
            File.Delete(file);
            throw new OesisException($"The downloaded installer does not match the expected SHA-256 (got {actual}).");
        }
        return file;
    }

    /// <summary>
    /// Method 50301 - InstallFromFiles. Runs a downloaded installer silently.
    /// The calling process must be running as administrator (root on macOS and Linux).
    /// </summary>
    public static InstallResult Install(this OesisClient oesis, LatestInstaller installer, string file)
    {
        OesisCall call = oesis.Invoke(50301, "InstallFromFiles", new JsonObject
        {
            ["signature"] = installer.Signature,
            ["path"] = file,
            ["patch_id"] = installer.PatchId,
        });

        return call.Succeeded
            ? new InstallResult(true, "Installed.")
            : new InstallResult(false, call.Error?["description"]?.ToString() is { Length: > 0 } reason
                ? $"{reason} (code {call.ReturnCode})"
                : $"The SDK returned code {call.ReturnCode}.");
    }

    private static string Text(JsonNode? node) => node?.ToString() ?? "";
}
