using System.Text.Json.Nodes;

namespace Oesis.Core;

/// <summary>The device's firmware, as the SDK reads it.</summary>
public sealed record BiosInfo(string Vendor, string Version, string ReleaseDate, string Model, string ModelCode);

/// <summary>The outcome of installing a driver, BIOS or firmware update.</summary>
public sealed record DriverInstallResult(bool Succeeded, bool RestartRequired, string Message);

/// <summary>A driver that is installed on the device.</summary>
public sealed record InstalledDriver(string Device, string Class, string Provider, string Version, string Date)
{
    /// <summary>The version an available update would bring this driver to, or "" when there is none.</summary>
    public string PatchAvailable { get; init; } = "";
}

/// <summary>A driver, BIOS or firmware update that applies to this device.</summary>
public sealed record DriverPatch(
    string Title,
    string Component,
    string Category,
    string Severity,
    string CurrentVersion,
    string TargetVersion,
    bool RebootRequired,
    string PatchId = "",
    string DownloadUrl = "",
    string Sha256 = "");

/// <summary>A CVE in the BIOS, firmware or a driver that this device is still exposed to.</summary>
public sealed record DriverCve(
    string Id,
    string Severity,                       // OPSWAT's rating: critical, important, moderate, low; "" when not rated
    string Category,                       // the kind of component it was found in
    string Description,
    IReadOnlyList<string> FixedByPatches,  // ids of the missing patches that fix it, as DetectDriverFirmwarePatches spells them
    DateTime? Published);

/// <summary>What the SDK said about BIOS, firmware and driver CVEs on this device.</summary>
public sealed record DriverVulnerabilityScan(
    IReadOnlyList<DriverCve> Cves,
    string Vendor,
    string MachineType,
    string Message,     // why there is no list, when there is none; "" otherwise
    string Json)
{
    /// <summary>Which manufacturers and machine types the CVE database covers, as it reports when loaded.</summary>
    public string Coverage { get; init; } = "";
}

/// <summary>Everything the driver and firmware scan found.</summary>
public sealed record DriverScan(
    BiosInfo? Bios,
    IReadOnlyList<InstalledDriver> Drivers,
    IReadOnlyList<DriverPatch> Patches,
    string Message);

/// <summary>
/// OESIS Driver and Firmware patching (Windows only): the BIOS version, the installed
/// drivers, and the driver, BIOS and firmware updates the manufacturer has released for
/// this exact model.
///
///   Method 50900 - LoadDriverFirmwareDatabase   load the catalogue (patch_driver_firmware.dat)
///   Method 50901 - CollectDeviceInventory       BIOS, model and every device with its driver
///   Method 50902 - DetectDriverFirmwarePatches  match the inventory against the catalogue
///   Method 50904 - GetDriverFirmwareVulnerabilities  the CVEs still open in the BIOS, firmware and drivers
///
/// The two databases share one slot: LoadDriverFirmwareDatabase (50900) takes either
/// patch_driver_firmware.dat (the patch catalogue) or driv.dat (the CVE database), and loading
/// one closes the other.
/// </summary>
public static class Drivers
{
    /// <summary>
    /// Method 50904 - GetDriverFirmwareVulnerabilities. The CVEs this device is still exposed to
    /// in its BIOS, firmware and drivers, matched from driv.dat. A CVE the device is already
    /// current on is not returned, so an empty list means none was found open. The SDK supports
    /// this for some manufacturers only; for the others it answers with an error, which is
    /// passed on as the message.
    /// </summary>
    public static DriverVulnerabilityScan ScanDriverVulnerabilities(this OesisClient oesis)
    {
        if (!OperatingSystem.IsWindows())
            return new DriverVulnerabilityScan([], "", "", "BIOS, firmware and driver vulnerabilities are available on Windows only.", "");

        // driv.dat is delivered beside patch_driver_firmware.dat.
        string? patchDatabase = oesis.Sdk.DriverDatabaseFile;
        string database = patchDatabase is null ? oesis.Sdk.DataFile("driv.dat") : Path.Combine(Path.GetDirectoryName(patchDatabase)!, "driv.dat");
        if (!File.Exists(database))
            return new DriverVulnerabilityScan([], "", "", "driv.dat was not found. Run the SDK downloader to get it.", "");

        OesisCall load = oesis.Invoke(50900, "LoadDriverFirmwareDatabase", new JsonObject { ["input_path"] = database });
        if (!load.Succeeded)
            return new DriverVulnerabilityScan([], "", "", $"The driver CVE database could not be loaded (code {load.ReturnCode}).", load.ResponseJson);

        // The load reply says what the database covers:
        // { "loaded_files": [ { "details": { "lenovo": { "number_of_cves": 505, "supported_models": ["20T4", "21F6"] } } } ] }
        string coverage = string.Join("; ", ((load.Result?["loaded_files"] as JsonArray)?.FirstOrDefault()?["details"] as JsonObject ?? [])
            .Select(vendor => $"{char.ToUpperInvariant(vendor.Key[0])}{vendor.Key[1..]}: {Text(vendor.Value?["number_of_cves"])} CVEs for machine types " +
                              string.Join(", ", (vendor.Value?["supported_models"] as JsonArray ?? []).Select(model => Text(model)))));
        coverage = coverage == "" ? "" : $"The driver CVE database (driv.dat) covers {coverage}.";

        OesisCall call = oesis.Invoke(50904, "GetDriverFirmwareVulnerabilities");

        // Loading driv.dat closed the patch catalogue: load it again so updates can still be installed.
        if (patchDatabase is not null)
            oesis.Invoke(50900, "LoadDriverFirmwareDatabase", new JsonObject { ["input_path"] = patchDatabase });

        if (!call.Succeeded)
        {
            string reason = call.Error?["description"]?.ToString() is { Length: > 0 } text ? text.Replace("Defines an error when ", "") : "no reason given";
            // Which device this is, to set beside what the database covers.
            JsonNode? system = oesis.Invoke(50901, "CollectDeviceInventory").Result?["inventory_collection"]?["system"];
            string device = system is null ? "this device"
                : $"this device ({Text(system["vendor"])} {Text(system["system_product_name"])}, machine type {Text(system["machine_type"])})";
            return new DriverVulnerabilityScan([], "", "",
                $"GetDriverFirmwareVulnerabilities was called, and the SDK has no BIOS, firmware or driver CVE data for {device}: {reason} (SDK code {call.ReturnCode}).",
                call.ResponseJson) { Coverage = coverage };
        }

        DriverCve[] cves = (call.Result?["cves"] as JsonArray ?? [])
            .Where(cve => cve is not null)
            .Select(cve => new DriverCve(
                Id: Text(cve!["cve"]),
                Severity: Text(cve["severity"]),
                Category: Text(cve["category"]),
                Description: Text(cve["description"]),
                FixedByPatches: (cve["fixed_patches"] as JsonArray ?? []).Select(p => Text(p)).Where(p => p != "").ToArray(),
                Published: long.TryParse(Text(cve["details"]?["published_epoch"]), out long seconds) && seconds > 0
                    ? DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime : null))
            .ToArray();

        return new DriverVulnerabilityScan(cves, Text(call.Result?["detected_vendor"]), Text(call.Result?["machine_type"]),
            cves.Length == 0 ? "No open CVE was found in the BIOS, firmware or drivers." : "", call.ResponseJson) { Coverage = coverage };
    }

    public static DriverScan ScanDrivers(this OesisClient oesis)
    {
        if (!OperatingSystem.IsWindows())
            return new DriverScan(null, [], [], "Driver and firmware scanning is available on Windows only.");

        if (oesis.Sdk.DriverDatabaseFile is not string database)
            return new DriverScan(null, [], [], "patch_driver_firmware.dat was not found. Run the SDK downloader to get it.");

        OesisCall load = oesis.Invoke(50900, "LoadDriverFirmwareDatabase", new JsonObject { ["input_path"] = database });
        if (!load.Succeeded)
            return new DriverScan(null, [], [], $"The driver catalogue could not be loaded (code {load.ReturnCode}).");

        // The inventory is useful on its own, whether or not the catalogue has updates for this model.
        JsonNode? inventory = oesis.Invoke(50901, "CollectDeviceInventory").Result?["inventory_collection"];
        BiosInfo? bios = inventory is null ? null : new BiosInfo(
            Vendor: Text(inventory["bios"]?["bios_vendor"]),
            Version: Text(inventory["bios"]?["bios_version"]),
            ReleaseDate: Text(inventory["bios"]?["release_date"]),
            Model: Text(inventory["system"]?["system_product_name"]),
            ModelCode: Text(inventory["system"]?["system_sku"]));

        InstalledDriver[] drivers = (inventory?["devices"] as JsonArray ?? [])
            .Where(d => d?["driver"]?["version"] is JsonNode version && version.ToString() != "n/a")
            .Select(d => new InstalledDriver(
                Device: Text(d!["name"]),
                Class: Text(d["class"]),
                Provider: Text(d["driver"]!["provider"]),
                Version: Text(d["driver"]!["version"]),
                Date: Text(d["driver"]!["date"])))
            .DistinctBy(d => (d.Device, d.Version))
            .OrderBy(d => d.Provider == "Microsoft") // the hardware vendors' own drivers first
            .ThenBy(d => d.Device, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        OesisCall detect = oesis.Invoke(50902, "DetectDriverFirmwarePatches");
        if (!detect.Succeeded)
        {
            // Code -1067: the catalogue has no data for this model, for example a virtual machine.
            int models = SupportedModels(load);
            return new DriverScan(bios, drivers, [],
                $"The driver catalogue covers {models} device models and this one ({bios?.Model}, code {bios?.ModelCode}) " +
                $"is not among them, so no updates can be offered (SDK code {detect.ReturnCode}).");
        }

        DriverPatch[] patches = (detect.Result?["patches"] as JsonArray ?? [])
            .Select(p => new DriverPatch(
                Title: Text(p!["title"]),
                Component: Text(p["component"]),
                Category: Text(p["category"]),
                Severity: Text(p["severity"]),
                CurrentVersion: Text(p["current_version"]),
                TargetVersion: Text(p["target_version"]),
                RebootRequired: Text(p["reboot_required"]) == "1",
                PatchId: Text(p["patch_id"]),
                DownloadUrl: Text((p["download_urls"] as JsonArray)?.FirstOrDefault()?["url"]),
                Sha256: Text((p["download_urls"] as JsonArray)?.FirstOrDefault()?["expected_sha256"])))
            .ToArray();

        // Mark the installed drivers an update applies to: the update's "current version" is theirs.
        drivers = drivers
            .Select(d => d with
            {
                PatchAvailable = patches.FirstOrDefault(p => p.CurrentVersion != "" && p.CurrentVersion == d.Version)?.TargetVersion ?? "",
            })
            .ToArray();

        return new DriverScan(bios, drivers, patches,
            patches.Length == 0 ? "The BIOS, firmware and drivers are up to date." : "");
    }

    /// <summary>
    /// Method 50903 - InstallDriverFirmwareUpdate. Installs an update that was downloaded with
    /// Patching.DownloadVerifiedAsync. Needs administrator rights; a BIOS update restarts the device.
    /// </summary>
    public static DriverInstallResult InstallDriverUpdate(this OesisClient oesis, DriverPatch patch, string file)
    {
        OesisCall call = oesis.Invoke(50903, "InstallDriverFirmwareUpdate", new JsonObject
        {
            ["patch_id"] = patch.PatchId,
            ["installer_path"] = file,
        });

        if (!call.Succeeded)
        {
            string reason = call.Error?["description"]?.ToString() is { Length: > 0 } text ? text : "The SDK returned an error";
            return new DriverInstallResult(false, false, $"{reason} (code {call.ReturnCode}).");
        }
        bool restart = Text(call.Result?["require_restart"]) is "true" or "1";
        return new DriverInstallResult(true, restart, restart ? "Installed. Restart the device to finish." : "Installed.");
    }

    /// <summary>How many device models the loaded catalogue has data for.</summary>
    private static int SupportedModels(OesisCall load) =>
        (load.Result?["loaded_files"] as JsonArray ?? [])
            .SelectMany(file => file?["details"] as JsonObject ?? [])
            .Sum(vendor => (vendor.Value?["supported_models"] as JsonArray)?.Count ?? 0);

    private static string Text(JsonNode? node) => node?.ToString() ?? "";
}
