using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oesis.Core;

/// <summary>An earlier version of a product that OPSWAT has approved as a rollback destination.</summary>
public sealed record RollbackTarget(
    IReadOnlyList<int> Signatures,
    string Product,
    string Version,
    string ReleaseDate,
    string Url,
    string Sha256);

/// <summary>
/// OESIS rollback: take an application back to an earlier, approved version, for example when
/// an update breaks something.
///
/// A rollback is an uninstall followed by an install of the older build. It is not an in-place
/// restore: the application's data, settings and cache are not kept.
///
///   1. find the approved target in the catalogue (patch_aggregation_v2.json, packages with
///      "is_rollback_target": true); an older version that is merely listed is not approved
///   2. download the older installer and check its SHA-256 (Patching.DownloadVerifiedAsync)
///   3. load patchv2.dat (method 50302); the v1 patch database cannot verify the version
///   4. remove the current version (method 40000, AppRemover)
///   5. install the older one (method 50301) with enable_rollback and requested_version
///
/// Needs SDK 4.3.6607.0 or newer and administrator rights.
/// </summary>
public static class Rollback
{
    /// <summary>Every approved rollback target in the catalogue. Reads a 25 MB file: call it off the UI thread.</summary>
    public static IReadOnlyList<RollbackTarget> ReadTargets(SdkLocation sdk)
    {
        if (sdk.CatalogDirectory is not string folder) return [];
        string file = Path.Combine(folder, "patch_aggregation_v2.json");
        if (!File.Exists(file)) return [];

        string architecture = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.X86 => "x86",
            Architecture.Arm64 => "arm64",
            _ => "",
        };

        // { "oesis": [ {header}, { "patch_aggregation_v2": { "<id>": { "product": { "name", "v4_signatures": [..] },
        //   "version", "release_date", "packages": [ { "download_links": [..], "architectures": [..], "sha256", "is_rollback_target" } ] } } } ] }
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(file));
        var targets = new List<RollbackTarget>();

        foreach (JsonElement section in document.RootElement.GetProperty("oesis").EnumerateArray())
        {
            if (!section.TryGetProperty("patch_aggregation_v2", out JsonElement records)) continue;
            IEnumerable<JsonElement> all = records.ValueKind == JsonValueKind.Object
                ? records.EnumerateObject().Select(p => p.Value)
                : records.EnumerateArray();

            foreach (JsonElement record in all)
            {
                if (!record.TryGetProperty("packages", out JsonElement packages) || packages.ValueKind != JsonValueKind.Array) continue;

                JsonElement[] approved = packages.EnumerateArray()
                    .Where(p => p.TryGetProperty("is_rollback_target", out JsonElement flag) && flag.ValueKind == JsonValueKind.True)
                    .ToArray();
                if (approved.Length == 0) continue;

                // Prefer the package built for this machine's architecture.
                JsonElement package = approved.FirstOrDefault(p => Strings(p, "architectures").Contains(architecture), approved[0]);
                JsonElement product = record.GetProperty("product");

                targets.Add(new RollbackTarget(
                    Signatures: product.TryGetProperty("v4_signatures", out JsonElement signatures)
                        ? signatures.EnumerateArray().Select(s => s.GetInt32()).ToArray()
                        : [],
                    Product: Text(product, "name"),
                    Version: Text(record, "version"),
                    ReleaseDate: Text(record, "release_date"),
                    Url: Strings(package, "download_links").FirstOrDefault() ?? "",
                    Sha256: Text(package, "sha256")));
            }
        }
        return targets;
    }

    /// <summary>
    /// Steps 3 to 5: load the v2 patch database, remove the installed version, install the older
    /// one. Returns a message for the user. The installer must already be downloaded and verified.
    /// </summary>
    public static InstallResult RollBack(this OesisClient oesis, int signature, RollbackTarget target, string installerFile)
    {
        string? database = FindPatchV2(oesis.Sdk);
        if (database is null)
            return new InstallResult(false, "patchv2.dat was not found. Run the SDK downloader to get it; nothing was changed.");

        OesisCall load = oesis.Invoke(50302, "LoadPatchDatabase", new JsonObject { ["dat_input_source_file"] = database });
        if (!load.Succeeded)
            return new InstallResult(false, $"patchv2.dat could not be loaded (code {load.ReturnCode}); nothing was changed.");

        OesisCall remove = oesis.Invoke(40000, "Uninstall", new JsonObject { ["signature"] = signature, ["type"] = "auto" });
        if (!remove.Succeeded)
            return new InstallResult(false, $"The installed version could not be removed (code {remove.ReturnCode}); nothing else was done.");

        OesisCall install = oesis.Invoke(50301, "InstallFromFiles", new JsonObject
        {
            ["signature"] = signature,
            ["path"] = installerFile,
            ["enable_rollback"] = true,                 // this is a downgrade
            ["requested_version"] = target.Version,     // the SDK stops if the installer is another version
        });

        oesis.LoadPatchDatabase(); // back to the patch database the rest of the app uses

        return install.Succeeded
            ? new InstallResult(true, $"Rolled back to {target.Version}.")
            : new InstallResult(false,
                $"The current version was removed, but installing {target.Version} failed (code {install.ReturnCode}). " +
                $"Install it by hand from {installerFile}.");
    }

    private static string? FindPatchV2(SdkLocation sdk)
    {
        if (File.Exists(sdk.DataFile("patchv2.dat"))) return sdk.DataFile("patchv2.dat");
        string? beside = sdk.PackageRoot is string root ? Path.Combine(root, "extract", "analog", "client", "patchv2.dat") : null;
        return beside is not null && File.Exists(beside) ? beside : null;
    }

    private static string Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement value) ? value.ToString() : "";

    private static string[] Strings(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(item => item.ToString()).ToArray()
            : [];
}
