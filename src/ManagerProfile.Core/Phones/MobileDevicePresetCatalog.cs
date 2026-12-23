using System.Globalization;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Phones;

public sealed record MobileDevicePresetSummary(
    PhoneOsType OsType,
    string Brand,
    string Model,
    string DeviceName,
    string Chipset,
    string GpuRenderer,
    int ScreenWidth,
    int ScreenHeight,
    int DensityDpi,
    double ScaleFactor,
    string? ModelIdentifier,
    string DefaultOsVersion)
{
    public string DisplayLabel => OsType == PhoneOsType.iOS
        ? $"{DeviceName} ({ModelIdentifier})"
        : $"{Brand} {DeviceName} ({Model})";

    public override string ToString() => DisplayLabel;
}

/// <summary>
/// Public read-only catalog over <see cref="MobileDevicePresets"/> so Desktop UI and callers
/// share a single source of truth without duplicating Android/iOS hardware presets.
/// </summary>
public static class MobileDevicePresetCatalog
{
    public static IReadOnlyList<MobileDevicePresetSummary> GetPresets(PhoneOsType osType) =>
        osType == PhoneOsType.iOS
            ? MobileDevicePresets.IosDevices
                .Select(d => new MobileDevicePresetSummary(
                    OsType: PhoneOsType.iOS,
                    Brand: "Apple",
                    Model: d.Model,
                    DeviceName: d.DeviceName,
                    Chipset: d.Chipset,
                    GpuRenderer: d.GpuRenderer,
                    ScreenWidth: d.ScreenWidth,
                    ScreenHeight: d.ScreenHeight,
                    DensityDpi: d.DensityDpi,
                    ScaleFactor: d.ScaleFactor,
                    ModelIdentifier: d.ModelIdentifier,
                    DefaultOsVersion: d.SupportedOsVersions[^1]))
                .ToArray()
            : MobileDevicePresets.AndroidDevices
                .Select(d => new MobileDevicePresetSummary(
                    OsType: PhoneOsType.Android,
                    Brand: d.Brand,
                    Model: d.Model,
                    DeviceName: d.DeviceName,
                    Chipset: d.Chipset,
                    GpuRenderer: d.GpuRenderer,
                    ScreenWidth: d.ScreenWidth,
                    ScreenHeight: d.ScreenHeight,
                    DensityDpi: d.DensityDpi,
                    ScaleFactor: d.ScaleFactor,
                    ModelIdentifier: null,
                    DefaultOsVersion: d.SupportedOsVersions[^1]))
                .ToArray();

    /// <summary>
    /// Generates a consistent <see cref="MobileDeviceSpec"/> pinned to a specific preset model.
    /// </summary>
    public static MobileDeviceSpec GenerateForPreset(
        MobileDevicePresetSummary preset,
        int? seed = null,
        string? timezone = null,
        string? locale = null)
    {
        ArgumentNullException.ThrowIfNull(preset);

        var generator = new MobileDeviceSpecGenerator();
        var resolvedSeed = seed ?? Random.Shared.Next(1, int.MaxValue);
        var normalizedTz = TimezoneLocaleHelper.NormalizeForStorage(timezone);
        var normalizedLocale = TimezoneLocaleHelper.NormalizeForStorage(locale);

        // Reuse the generator's deterministic identity creation & validation, then pin hardware to chosen preset.
        var baseSpec = generator.Generate(
            preset.OsType,
            resolvedSeed,
            preferredBrand: preset.OsType == PhoneOsType.Android ? preset.Brand : "Apple",
            timezone: normalizedTz,
            locale: normalizedLocale);

        if (preset.OsType == PhoneOsType.Android)
        {
            var matched = MobileDevicePresets.AndroidDevices.FirstOrDefault(d =>
                string.Equals(d.Brand, preset.Brand, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(d.Model, preset.Model, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"Unknown Android preset '{preset.Brand} {preset.Model}'.", nameof(preset));

            var rngIdx = Math.Abs(resolvedSeed);
            baseSpec.Brand = matched.Brand;
            baseSpec.Model = matched.Model;
            baseSpec.DeviceName = matched.DeviceName;
            baseSpec.Chipset = matched.Chipset;
            baseSpec.GpuRenderer = matched.GpuRenderer;
            baseSpec.RamGb = matched.RamOptionsGb[rngIdx % matched.RamOptionsGb.Length];
            baseSpec.StorageGb = matched.StorageOptionsGb[rngIdx % matched.StorageOptionsGb.Length];
            baseSpec.ScreenWidth = matched.ScreenWidth;
            baseSpec.ScreenHeight = matched.ScreenHeight;
            baseSpec.DensityDpi = matched.DensityDpi;
            baseSpec.ScaleFactor = matched.ScaleFactor;
            baseSpec.OsVersion = matched.SupportedOsVersions[rngIdx % matched.SupportedOsVersions.Length];
            var tac = matched.TacPrefixes[rngIdx % matched.TacPrefixes.Length];
            var suffix = (Math.Abs(resolvedSeed * 31 + 17) % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
            baseSpec.Imei = LuhnHelper.CompleteImei($"{tac}{suffix}");
            var buildNumber = (10 + (rngIdx % 89)).ToString("D2", CultureInfo.InvariantCulture);
            var incremental = (100000 + (Math.Abs(resolvedSeed * 17) % 899999)).ToString(CultureInfo.InvariantCulture);
            baseSpec.BuildFingerprint =
                $"{matched.Brand.ToLowerInvariant()}/{matched.ProductCode}/{matched.ProductCode}:{baseSpec.OsVersion}/{matched.BuildTagPrefix}.0{buildNumber}/{incremental}:user/release-keys";
            baseSpec.SecurityPatch = MobileDevicePresets.SecurityPatchByAndroidMajor.TryGetValue(baseSpec.OsVersion, out var patch)
                ? patch
                : "2024-11-05";
        }
        else
        {
            var matched = MobileDevicePresets.IosDevices.FirstOrDefault(d =>
                string.Equals(d.ModelIdentifier, preset.ModelIdentifier, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"Unknown iOS preset '{preset.ModelIdentifier}'.", nameof(preset));

            var rngIdx = Math.Abs(resolvedSeed);
            baseSpec.Brand = "Apple";
            baseSpec.Model = matched.Model;
            baseSpec.DeviceName = matched.DeviceName;
            baseSpec.ModelIdentifier = matched.ModelIdentifier;
            baseSpec.Chipset = matched.Chipset;
            baseSpec.GpuRenderer = matched.GpuRenderer;
            baseSpec.RamGb = matched.RamOptionsGb[rngIdx % matched.RamOptionsGb.Length];
            baseSpec.StorageGb = matched.StorageOptionsGb[rngIdx % matched.StorageOptionsGb.Length];
            baseSpec.ScreenWidth = matched.ScreenWidth;
            baseSpec.ScreenHeight = matched.ScreenHeight;
            baseSpec.DensityDpi = matched.DensityDpi;
            baseSpec.ScaleFactor = matched.ScaleFactor;
            baseSpec.OsVersion = matched.SupportedOsVersions[rngIdx % matched.SupportedOsVersions.Length];
            var tail = baseSpec.Udid is { Length: >= 16 } ? baseSpec.Udid[^16..] : "0000000000000001";
            baseSpec.Udid = $"{matched.UdidPrefix}-{tail}";
        }

        return baseSpec;
    }
}
