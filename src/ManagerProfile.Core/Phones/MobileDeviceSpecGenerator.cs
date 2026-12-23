using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Phones;

public sealed partial class MobileDeviceSpecGenerator : IMobileDeviceSpecGenerator
{
    public MobileDeviceSpec Generate(
        PhoneOsType osType,
        int? seed = null,
        string? preferredBrand = null,
        string? timezone = null,
        string? locale = null)
    {
        if (!Enum.IsDefined(osType))
        {
            throw new ArgumentOutOfRangeException(nameof(osType), osType, "Unsupported phone OS type.");
        }

        var resolvedSeed = seed ?? Random.Shared.Next(1, int.MaxValue);
        var normalizedBrand = string.IsNullOrWhiteSpace(preferredBrand) ? null : preferredBrand.Trim();
        var rng = CreateDeterministicPrng(osType, resolvedSeed, normalizedBrand);

        var normalizedTimezone = TimezoneLocaleHelper.NormalizeForStorage(timezone);
        var normalizedLocale = TimezoneLocaleHelper.NormalizeForStorage(locale);
        var language = ExtractLanguage(normalizedLocale);
        var carrier = SelectCarrier(normalizedLocale, ref rng);
        var lat = Math.Round(carrier.BaseLatitude + ((rng.NextUnitDouble() - 0.5) * 0.12), 6);
        var lon = Math.Round(carrier.BaseLongitude + ((rng.NextUnitDouble() - 0.5) * 0.12), 6);

        var spec = osType == PhoneOsType.Android
            ? GenerateAndroid(resolvedSeed, normalizedBrand, normalizedTimezone, normalizedLocale, language, carrier, lat, lon, ref rng)
            : GenerateIos(resolvedSeed, normalizedBrand, normalizedTimezone, normalizedLocale, language, carrier, lat, lon, ref rng);

        var violations = ValidateConsistency(spec);
        if (violations.Count > 0)
        {
            throw new InvalidOperationException($"Generated inconsistent MobileDeviceSpec: {string.Join("; ", violations)}");
        }

        return spec;
    }

    public IReadOnlyList<string> ValidateConsistency(MobileDeviceSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var errors = new List<string>();

        if (!Enum.IsDefined(spec.OsType))
        {
            errors.Add($"Unsupported OsType: '{spec.OsType}'.");
            return errors;
        }

        RequireNonEmpty(spec.OsVersion, nameof(spec.OsVersion), errors);
        RequireNonEmpty(spec.Brand, nameof(spec.Brand), errors);
        RequireNonEmpty(spec.Model, nameof(spec.Model), errors);
        RequireNonEmpty(spec.DeviceName, nameof(spec.DeviceName), errors);
        RequireNonEmpty(spec.Chipset, nameof(spec.Chipset), errors);
        RequireNonEmpty(spec.GpuRenderer, nameof(spec.GpuRenderer), errors);
        RequireNonEmpty(spec.CarrierName, nameof(spec.CarrierName), errors);

        if (spec.RamGb <= 0)
            errors.Add($"RamGb must be positive, got {spec.RamGb}.");
        if (spec.StorageGb <= 0)
            errors.Add($"StorageGb must be positive, got {spec.StorageGb}.");
        if (spec.ScreenWidth <= 0 || spec.ScreenHeight <= 0)
            errors.Add($"Screen resolution must be positive, got {spec.ScreenWidth}x{spec.ScreenHeight}.");
        if (spec.DensityDpi <= 0)
            errors.Add($"DensityDpi must be positive, got {spec.DensityDpi}.");
        if (spec.ScaleFactor <= 0)
            errors.Add($"ScaleFactor must be positive, got {spec.ScaleFactor}.");

        if (!MacRegex().IsMatch(spec.WifiMac ?? string.Empty))
            errors.Add($"Invalid WifiMac format: '{spec.WifiMac}'.");
        if (!MacRegex().IsMatch(spec.BluetoothMac ?? string.Empty))
            errors.Add($"Invalid BluetoothMac format: '{spec.BluetoothMac}'.");
        if (string.Equals(spec.WifiMac, spec.BluetoothMac, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(spec.WifiMac))
            errors.Add("WifiMac and BluetoothMac must not be identical.");

        if (!ThreeDigitsRegex().IsMatch(spec.Mcc ?? string.Empty))
            errors.Add($"MCC must be 3 digits, got '{spec.Mcc}'.");
        if (!TwoOrThreeDigitsRegex().IsMatch(spec.Mnc ?? string.Empty))
            errors.Add($"MNC must be 2-3 digits, got '{spec.Mnc}'.");

        if (spec.Latitude is < -90 or > 90)
            errors.Add($"Latitude out of range [-90, 90]: {spec.Latitude}.");
        if (spec.Longitude is < -180 or > 180)
            errors.Add($"Longitude out of range [-180, 180]: {spec.Longitude}.");

        if (spec.OsType == PhoneOsType.Android)
        {
            ValidateAndroid(spec, errors);
        }
        else
        {
            ValidateIos(spec, errors);
        }

        return errors;
    }

    private static MobileDeviceSpec GenerateAndroid(
        int seed,
        string? preferredBrand,
        string timezone,
        string locale,
        string language,
        CarrierPreset carrier,
        double latitude,
        double longitude,
        ref SplitMix64 rng)
    {
        var candidates = MobileDevicePresets.AndroidDevices.AsEnumerable();
        if (preferredBrand is not null)
        {
            candidates = candidates.Where(d =>
                string.Equals(d.Brand, preferredBrand, StringComparison.OrdinalIgnoreCase));
        }

        var list = candidates.ToArray();
        if (list.Length == 0)
        {
            throw new ArgumentException(
                $"No Android device presets found matching preferred brand '{preferredBrand}'.",
                nameof(preferredBrand));
        }

        var preset = list[rng.NextInt(list.Length)];
        var osVersion = preset.SupportedOsVersions[rng.NextInt(preset.SupportedOsVersions.Length)];
        var ramGb = preset.RamOptionsGb[rng.NextInt(preset.RamOptionsGb.Length)];
        var storageGb = preset.StorageOptionsGb[rng.NextInt(preset.StorageOptionsGb.Length)];
        var tac = preset.TacPrefixes[rng.NextInt(preset.TacPrefixes.Length)];
        var imeiSuffix = rng.NextInt(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        var imei = LuhnHelper.CompleteImei($"{tac}{imeiSuffix}");
        var androidId = GenerateHexString(16, ref rng);
        var buildNumber = rng.NextInt(10, 99).ToString("D2", CultureInfo.InvariantCulture);
        var incremental = rng.NextInt(100000, 999999).ToString(CultureInfo.InvariantCulture);
        var brandLower = preset.Brand.ToLowerInvariant();
        var buildFingerprint =
            $"{brandLower}/{preset.ProductCode}/{preset.ProductCode}:{osVersion}/{preset.BuildTagPrefix}.0{buildNumber}/{incremental}:user/release-keys";
        var serialNumber = $"{preset.SerialPrefix}{GenerateUpperAlphanumeric(8, ref rng)}";
        var securityPatch = MobileDevicePresets.SecurityPatchByAndroidMajor.TryGetValue(osVersion, out var patch)
            ? patch
            : "2024-11-05";

        var wifiMac = GenerateMacAddress(ref rng);
        var btMac = GenerateDifferentMacAddress(wifiMac, ref rng);

        return new MobileDeviceSpec
        {
            Seed = seed,
            OsType = PhoneOsType.Android,
            OsVersion = osVersion,
            Brand = preset.Brand,
            Model = preset.Model,
            DeviceName = preset.DeviceName,
            Chipset = preset.Chipset,
            GpuRenderer = preset.GpuRenderer,
            RamGb = ramGb,
            StorageGb = storageGb,
            ScreenWidth = preset.ScreenWidth,
            ScreenHeight = preset.ScreenHeight,
            DensityDpi = preset.DensityDpi,
            ScaleFactor = preset.ScaleFactor,
            WifiMac = wifiMac,
            BluetoothMac = btMac,
            CarrierName = carrier.CarrierName,
            Mcc = carrier.Mcc,
            Mnc = carrier.Mnc,
            Latitude = latitude,
            Longitude = longitude,
            Timezone = timezone,
            Locale = locale,
            Language = language,
            Imei = imei,
            AndroidId = androidId,
            BuildFingerprint = buildFingerprint,
            SerialNumber = serialNumber,
            SecurityPatch = securityPatch,
            Udid = null,
            Idfa = null,
            Idfv = null,
            ModelIdentifier = null,
            IosSerialNumber = null,
        };
    }

    private static MobileDeviceSpec GenerateIos(
        int seed,
        string? preferredBrand,
        string timezone,
        string locale,
        string language,
        CarrierPreset carrier,
        double latitude,
        double longitude,
        ref SplitMix64 rng)
    {
        if (preferredBrand is not null && !string.Equals(preferredBrand, "Apple", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"No iOS device presets found matching preferred brand '{preferredBrand}'. Only 'Apple' is valid for iOS.",
                nameof(preferredBrand));
        }

        var preset = MobileDevicePresets.IosDevices[rng.NextInt(MobileDevicePresets.IosDevices.Count)];
        var osVersion = preset.SupportedOsVersions[rng.NextInt(preset.SupportedOsVersions.Length)];
        var ramGb = preset.RamOptionsGb[rng.NextInt(preset.RamOptionsGb.Length)];
        var storageGb = preset.StorageOptionsGb[rng.NextInt(preset.StorageOptionsGb.Length)];
        var udid = $"{preset.UdidPrefix}-{GenerateHexString(16, ref rng).ToUpperInvariant()}";
        var idfa = GenerateDeterministicGuid(ref rng).ToString("D").ToUpperInvariant();
        var idfv = GenerateDeterministicGuid(ref rng).ToString("D").ToUpperInvariant();
        var serial = $"{preset.SerialPrefix}{GenerateUpperAlphanumeric(9, ref rng)}";
        var wifiMac = GenerateMacAddress(ref rng);
        var btMac = GenerateDifferentMacAddress(wifiMac, ref rng);

        return new MobileDeviceSpec
        {
            Seed = seed,
            OsType = PhoneOsType.iOS,
            OsVersion = osVersion,
            Brand = "Apple",
            Model = preset.Model,
            DeviceName = preset.DeviceName,
            Chipset = preset.Chipset,
            GpuRenderer = preset.GpuRenderer,
            RamGb = ramGb,
            StorageGb = storageGb,
            ScreenWidth = preset.ScreenWidth,
            ScreenHeight = preset.ScreenHeight,
            DensityDpi = preset.DensityDpi,
            ScaleFactor = preset.ScaleFactor,
            WifiMac = wifiMac,
            BluetoothMac = btMac,
            CarrierName = carrier.CarrierName,
            Mcc = carrier.Mcc,
            Mnc = carrier.Mnc,
            Latitude = latitude,
            Longitude = longitude,
            Timezone = timezone,
            Locale = locale,
            Language = language,
            Imei = null,
            AndroidId = null,
            BuildFingerprint = null,
            SerialNumber = null,
            SecurityPatch = null,
            Udid = udid,
            Idfa = idfa,
            Idfv = idfv,
            ModelIdentifier = preset.ModelIdentifier,
            IosSerialNumber = serial,
        };
    }

    private static void ValidateAndroid(MobileDeviceSpec spec, List<string> errors)
    {
        // Strict cross-OS guard: iOS fields must be null/empty on Android.
        if (!string.IsNullOrEmpty(spec.Udid))
            errors.Add("Android spec must not populate Udid.");
        if (!string.IsNullOrEmpty(spec.Idfa))
            errors.Add("Android spec must not populate Idfa.");
        if (!string.IsNullOrEmpty(spec.Idfv))
            errors.Add("Android spec must not populate Idfv.");
        if (!string.IsNullOrEmpty(spec.ModelIdentifier))
            errors.Add("Android spec must not populate ModelIdentifier.");
        if (!string.IsNullOrEmpty(spec.IosSerialNumber))
            errors.Add("Android spec must not populate IosSerialNumber.");

        if (string.Equals(spec.Brand, "Apple", StringComparison.OrdinalIgnoreCase))
            errors.Add("Android spec cannot use Brand 'Apple'.");
        if (spec.Chipset.Contains("Apple", StringComparison.OrdinalIgnoreCase))
            errors.Add($"Android spec cannot use Apple chipset '{spec.Chipset}'.");
        if (spec.GpuRenderer.Contains("Apple GPU", StringComparison.OrdinalIgnoreCase))
            errors.Add($"Android spec cannot use Apple GPU renderer '{spec.GpuRenderer}'.");

        if (!LuhnHelper.IsValidImei(spec.Imei))
            errors.Add($"Android IMEI '{spec.Imei}' must be 15 digits passing Luhn check.");

        if (!Hex16Regex().IsMatch(spec.AndroidId ?? string.Empty))
            errors.Add($"AndroidId '{spec.AndroidId}' must be exactly 16 hex characters.");

        if (string.IsNullOrWhiteSpace(spec.SerialNumber))
            errors.Add("Android SerialNumber is required.");

        if (string.IsNullOrWhiteSpace(spec.SecurityPatch) || !DateIsoRegex().IsMatch(spec.SecurityPatch))
            errors.Add($"Android SecurityPatch '{spec.SecurityPatch}' must be in yyyy-MM-dd format.");

        if (!AndroidMajorRegex().IsMatch(spec.OsVersion))
        {
            errors.Add($"Android OsVersion '{spec.OsVersion}' must be between 11 and 15.");
        }

        if (string.IsNullOrWhiteSpace(spec.BuildFingerprint))
        {
            errors.Add("Android BuildFingerprint is required.");
        }
        else
        {
            var expectedBrandPrefix = $"{spec.Brand.ToLowerInvariant()}/";
            if (!spec.BuildFingerprint.StartsWith(expectedBrandPrefix, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"Android BuildFingerprint '{spec.BuildFingerprint}' does not match brand '{spec.Brand}'.");
            }

            if (!spec.BuildFingerprint.Contains($":{spec.OsVersion}/", StringComparison.Ordinal))
            {
                errors.Add($"Android BuildFingerprint '{spec.BuildFingerprint}' does not match OsVersion '{spec.OsVersion}'.");
            }
        }

        var matchingPreset = MobileDevicePresets.AndroidDevices.FirstOrDefault(p =>
            string.Equals(p.Brand, spec.Brand, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(p.Model, spec.Model, StringComparison.OrdinalIgnoreCase));
        if (matchingPreset is not null)
        {
            if (!string.Equals(matchingPreset.Chipset, spec.Chipset, StringComparison.OrdinalIgnoreCase))
                errors.Add($"Chipset '{spec.Chipset}' does not match {matchingPreset.Brand} {matchingPreset.DeviceName} (expected '{matchingPreset.Chipset}').");
            if (!string.Equals(matchingPreset.GpuRenderer, spec.GpuRenderer, StringComparison.OrdinalIgnoreCase))
                errors.Add($"GpuRenderer '{spec.GpuRenderer}' does not match {matchingPreset.Brand} {matchingPreset.DeviceName} (expected '{matchingPreset.GpuRenderer}').");
            if (matchingPreset.ScreenWidth != spec.ScreenWidth || matchingPreset.ScreenHeight != spec.ScreenHeight)
                errors.Add($"Screen {spec.ScreenWidth}x{spec.ScreenHeight} does not match {matchingPreset.DeviceName} (expected {matchingPreset.ScreenWidth}x{matchingPreset.ScreenHeight}).");
        }
    }

    private static void ValidateIos(MobileDeviceSpec spec, List<string> errors)
    {
        // Strict cross-OS guard: Android fields must be null/empty on iOS.
        if (!string.IsNullOrEmpty(spec.Imei))
            errors.Add("iOS spec must not populate Imei.");
        if (!string.IsNullOrEmpty(spec.AndroidId))
            errors.Add("iOS spec must not populate AndroidId.");
        if (!string.IsNullOrEmpty(spec.BuildFingerprint))
            errors.Add("iOS spec must not populate BuildFingerprint.");
        if (!string.IsNullOrEmpty(spec.SerialNumber))
            errors.Add("iOS spec must not populate SerialNumber.");
        if (!string.IsNullOrEmpty(spec.SecurityPatch))
            errors.Add("iOS spec must not populate SecurityPatch.");

        if (!string.Equals(spec.Brand, "Apple", StringComparison.OrdinalIgnoreCase))
            errors.Add($"iOS spec Brand must be 'Apple', got '{spec.Brand}'.");
        if (!spec.Chipset.StartsWith("Apple A", StringComparison.OrdinalIgnoreCase))
            errors.Add($"iOS spec Chipset must be an Apple A-series chip, got '{spec.Chipset}'.");
        if (!string.Equals(spec.GpuRenderer, "Apple GPU", StringComparison.OrdinalIgnoreCase))
            errors.Add($"iOS spec GpuRenderer must be 'Apple GPU', got '{spec.GpuRenderer}'.");
        if (Math.Abs(spec.ScaleFactor - 3.0) > 0.01)
            errors.Add($"iOS spec ScaleFactor must be 3.0 (@3x), got {spec.ScaleFactor}.");

        if (!IosUdidRegex().IsMatch(spec.Udid ?? string.Empty))
            errors.Add($"iOS Udid '{spec.Udid}' does not match expected Apple UDID format.");
        if (!Guid.TryParse(spec.Idfa, out _))
            errors.Add($"iOS Idfa '{spec.Idfa}' must be a valid UUID.");
        if (!Guid.TryParse(spec.Idfv, out _))
            errors.Add($"iOS Idfv '{spec.Idfv}' must be a valid UUID.");
        if (string.IsNullOrWhiteSpace(spec.IosSerialNumber))
            errors.Add("iOS IosSerialNumber is required.");
        if (string.IsNullOrWhiteSpace(spec.ModelIdentifier))
            errors.Add("iOS ModelIdentifier is required.");

        if (!IosVersionRegex().IsMatch(spec.OsVersion))
        {
            errors.Add($"iOS OsVersion '{spec.OsVersion}' must be in major 16–18 range.");
        }

        var matchingPreset = MobileDevicePresets.IosDevices.FirstOrDefault(p =>
            string.Equals(p.ModelIdentifier, spec.ModelIdentifier, StringComparison.OrdinalIgnoreCase));
        if (matchingPreset is null)
        {
            errors.Add($"Unknown iOS ModelIdentifier '{spec.ModelIdentifier}'.");
        }
        else
        {
            if (!string.Equals(matchingPreset.Model, spec.Model, StringComparison.OrdinalIgnoreCase))
                errors.Add($"iOS Model '{spec.Model}' does not match ModelIdentifier '{spec.ModelIdentifier}' (expected '{matchingPreset.Model}').");
            if (!string.Equals(matchingPreset.Chipset, spec.Chipset, StringComparison.OrdinalIgnoreCase))
                errors.Add($"iOS Chipset '{spec.Chipset}' does not match '{spec.ModelIdentifier}' (expected '{matchingPreset.Chipset}').");
            if (matchingPreset.ScreenWidth != spec.ScreenWidth || matchingPreset.ScreenHeight != spec.ScreenHeight)
                errors.Add($"iOS Screen {spec.ScreenWidth}x{spec.ScreenHeight} does not match '{spec.ModelIdentifier}' (expected {matchingPreset.ScreenWidth}x{matchingPreset.ScreenHeight}).");
        }
    }

    private static CarrierPreset SelectCarrier(string normalizedLocale, ref SplitMix64 rng)
    {
        if (!string.IsNullOrEmpty(normalizedLocale))
        {
            var dashIndex = normalizedLocale.IndexOf('-');
            if (dashIndex > 0 && dashIndex < normalizedLocale.Length - 1)
            {
                var region = normalizedLocale[(dashIndex + 1)..];
                var matches = MobileDevicePresets.Carriers
                    .Where(c => string.Equals(c.CountryCode, region, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                if (matches.Length > 0)
                {
                    return matches[rng.NextInt(matches.Length)];
                }
            }
        }

        return MobileDevicePresets.Carriers[rng.NextInt(MobileDevicePresets.Carriers.Count)];
    }

    private static string ExtractLanguage(string normalizedLocale)
    {
        if (string.IsNullOrEmpty(normalizedLocale))
        {
            return string.Empty;
        }

        var dashIndex = normalizedLocale.IndexOf('-');
        return (dashIndex > 0 ? normalizedLocale[..dashIndex] : normalizedLocale).ToLowerInvariant();
    }

    private static void RequireNonEmpty(string? value, string fieldName, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add($"{fieldName} cannot be empty.");
        }
    }

    private static string GenerateMacAddress(ref SplitMix64 rng)
    {
        Span<byte> bytes = stackalloc byte[6];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte)rng.NextInt(0, 256);
        }

        // Locally administered unicast address: clear multicast bit (0), set local bit (1).
        bytes[0] = (byte)((bytes[0] & 0xFE) | 0x02);
        return string.Join(":", bytes.ToArray().Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
    }

    private static string GenerateDifferentMacAddress(string existingMac, ref SplitMix64 rng)
    {
        var candidate = GenerateMacAddress(ref rng);
        if (string.Equals(candidate, existingMac, StringComparison.OrdinalIgnoreCase))
        {
            candidate = GenerateMacAddress(ref rng);
        }

        return candidate;
    }

    private static string GenerateHexString(int length, ref SplitMix64 rng)
    {
        const string HexChars = "0123456789abcdef";
        var chars = new char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = HexChars[rng.NextInt(HexChars.Length)];
        }

        return new string(chars);
    }

    private static string GenerateUpperAlphanumeric(int length, ref SplitMix64 rng)
    {
        const string Chars = "0123456789ABCDEFGHJKLMNPQRSTUVWXYZ";
        var chars = new char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = Chars[rng.NextInt(Chars.Length)];
        }

        return new string(chars);
    }

    private static Guid GenerateDeterministicGuid(ref SplitMix64 rng)
    {
        Span<byte> bytes = stackalloc byte[16];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[..8], rng.NextUInt64());
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[8..], rng.NextUInt64());
        // RFC 4122 v4 variant & version bits.
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x40);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    private static SplitMix64 CreateDeterministicPrng(PhoneOsType osType, int seed, string? preferredBrand)
    {
        var input = $"{osType}|{seed}|{preferredBrand?.ToLowerInvariant() ?? string.Empty}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        var state = BinaryPrimitives.ReadUInt64LittleEndian(hash);
        return new SplitMix64(state);
    }

    private struct SplitMix64(ulong state)
    {
        private ulong _state = state;

        public ulong NextUInt64()
        {
            _state += 0x9E3779B97F4A7C15UL;
            var z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        public int NextInt(int exclusiveMax) =>
            (int)(NextUInt64() % (ulong)exclusiveMax);

        public int NextInt(int inclusiveMin, int exclusiveMax) =>
            inclusiveMin + NextInt(exclusiveMax - inclusiveMin);

        public double NextUnitDouble() =>
            (NextUInt64() >> 11) * (1.0 / (1UL << 53));
    }

    [GeneratedRegex("^[0-9A-Fa-f]{2}(:[0-9A-Fa-f]{2}){5}$")]
    private static partial Regex MacRegex();

    [GeneratedRegex("^[0-9]{3}$")]
    private static partial Regex ThreeDigitsRegex();

    [GeneratedRegex("^[0-9]{2,3}$")]
    private static partial Regex TwoOrThreeDigitsRegex();

    [GeneratedRegex("^[0-9a-fA-F]{16}$")]
    private static partial Regex Hex16Regex();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")]
    private static partial Regex DateIsoRegex();

    [GeneratedRegex("^(1[1-5])(\\.\\d+)?$")]
    private static partial Regex AndroidMajorRegex();

    [GeneratedRegex("^(1[6-8])(\\.\\d+)?$")]
    private static partial Regex IosVersionRegex();

    [GeneratedRegex("^([0-9A-Fa-f]{8}-[0-9A-Fa-f]{16}|[0-9A-Fa-f]{40})$")]
    private static partial Regex IosUdidRegex();
}
