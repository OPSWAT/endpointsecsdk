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
/// </summary>
public static class Drivers
{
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
