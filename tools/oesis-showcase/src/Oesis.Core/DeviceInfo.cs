using System.Text.Json.Nodes;

namespace Oesis.Core;

/// <summary>The operating system, as the SDK reports it.</summary>
public sealed record OperatingSystemInfo(string Name, string Version, string Build, string Architecture, string ComputerType);

/// <summary>The device's make and model.</summary>
public sealed record DeviceModel(string Manufacturer, string Model, bool IsVirtual);

/// <summary>Where the device is, from the operating system's location service.</summary>
public sealed record GeoLocation(string Country, string CountryCode, string Latitude, string Longitude);

/// <summary>
/// OESIS Device Info: what is this machine?
/// </summary>
public static class DeviceInfo
{
    /// <summary>Method 1 - GetOSInfo.</summary>
    public static OperatingSystemInfo? GetOperatingSystem(this OesisClient oesis)
    {
        OesisCall call = oesis.Invoke(1, "GetOSInfo");
        if (call.Result is not JsonNode os) return null;

        return new OperatingSystemInfo(
            Name: Text(os["name"]),
            Version: Text(os["version"]),
            Build: Text(os["build"]),
            Architecture: Text(os["architecture"]),
            ComputerType: Text(os["details"]?["computer_type"]));
    }

    /// <summary>Method 30001 - GetPCModel, plus method 30006 - IsCurrentDeviceVirtual.</summary>
    public static DeviceModel GetModel(this OesisClient oesis)
    {
        OesisCall model = oesis.Invoke(30001, "GetPCModel");
        OesisCall isVirtual = oesis.Invoke(30006, "IsCurrentDeviceVirtual");

        return new DeviceModel(
            Manufacturer: Text(model.Result?["manufacturer"]),
            Model: Text(model.Result?["model"]),
            IsVirtual: isVirtual.Result?["is_virtual"]?.GetValue<bool>() ?? false);
    }

    /// <summary>
    /// Method 30003 - GetPCComponents. Hardware inventory (network adapters, video cards, ...)
    /// as the SDK returns it; the shape differs per platform, so it is left as JSON.
    /// </summary>
    public static JsonNode? GetHardware(this OesisClient oesis) =>
        oesis.Invoke(30003, "GetPCComponents").Result;

    /// <summary>
    /// Method 30011 - GetGeoLocation. Null when the operating system's location service is off.
    /// (Method 30012 can turn it on; this demo does not change system settings.)
    /// </summary>
    public static GeoLocation? GetLocation(this OesisClient oesis)
    {
        OesisCall call = oesis.Invoke(30011, "GetGeoLocation");
        if (!call.Succeeded || call.Result is not JsonNode result) return null;

        return new GeoLocation(
            Country: Text(result["country"]?["friendly_name"]),
            CountryCode: Text(result["country"]?["iso2_code"]),
            Latitude: Text(result["coordinates"]?["latitude"]),
            Longitude: Text(result["coordinates"]?["longitude"]));
    }

    private static string Text(JsonNode? node) => node?.GetValue<string>() ?? "";
}
