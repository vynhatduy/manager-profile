using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Phones;

namespace ManagerProfile.Core.Tests;

public sealed class MobileDeviceSpecGeneratorTests
{
    private readonly MobileDeviceSpecGenerator _generator = new();

    [Theory]
    [InlineData(PhoneOsType.Android, 12345)]
    [InlineData(PhoneOsType.Android, 987654)]
    [InlineData(PhoneOsType.iOS, 42)]
    [InlineData(PhoneOsType.iOS, 777777)]
    public void Generate_IsDeterministicForSameSeedAndOs(PhoneOsType osType, int seed)
    {
        var first = _generator.Generate(osType, seed);
        var second = _generator.Generate(osType, seed);

        Assert.Equal(first.ToJson(), second.ToJson());
        Assert.Empty(_generator.ValidateConsistency(first));
    }

    [Fact]
    public void Generate_Android_ProducesValidLuhnImei_HexAndroidId_AndNullIosFields()
    {
        for (var seed = 1; seed <= 40; seed++)
        {
            var spec = _generator.Generate(PhoneOsType.Android, seed);

            Assert.Equal(PhoneOsType.Android, spec.OsType);
            Assert.NotNull(spec.Imei);
            Assert.Equal(15, spec.Imei!.Length);
            Assert.True(LuhnHelper.IsValidImei(spec.Imei), $"IMEI failed Luhn check: {spec.Imei}");
            Assert.Matches("^[0-9a-f]{16}$", spec.AndroidId!);
            Assert.StartsWith(spec.Brand.ToLowerInvariant() + "/", spec.BuildFingerprint!, StringComparison.OrdinalIgnoreCase);
            Assert.Contains($":{spec.OsVersion}/", spec.BuildFingerprint!, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(spec.SerialNumber));
            Assert.False(string.IsNullOrWhiteSpace(spec.SecurityPatch));

            // Strict separation: zero iOS fields populated.
            Assert.Null(spec.Udid);
            Assert.Null(spec.Idfa);
            Assert.Null(spec.Idfv);
            Assert.Null(spec.ModelIdentifier);
            Assert.Null(spec.IosSerialNumber);

            Assert.Empty(_generator.ValidateConsistency(spec));
        }
    }

    [Fact]
    public void Generate_Ios_ProducesValidUuids_Udid_ModelIdentifier_AndNullAndroidFields()
    {
        for (var seed = 1; seed <= 40; seed++)
        {
            var spec = _generator.Generate(PhoneOsType.iOS, seed);

            Assert.Equal(PhoneOsType.iOS, spec.OsType);
            Assert.Equal("Apple", spec.Brand);
            Assert.Equal("Apple GPU", spec.GpuRenderer);
            Assert.StartsWith("Apple A", spec.Chipset, StringComparison.Ordinal);
            Assert.Equal(3.0, spec.ScaleFactor);
            Assert.False(string.IsNullOrWhiteSpace(spec.Udid));
            Assert.True(Guid.TryParse(spec.Idfa, out _));
            Assert.True(Guid.TryParse(spec.Idfv, out _));
            Assert.StartsWith("iPhone", spec.ModelIdentifier!, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(spec.IosSerialNumber));

            // Strict separation: zero Android fields populated.
            Assert.Null(spec.Imei);
            Assert.Null(spec.AndroidId);
            Assert.Null(spec.BuildFingerprint);
            Assert.Null(spec.SerialNumber);
            Assert.Null(spec.SecurityPatch);

            Assert.Empty(_generator.ValidateConsistency(spec));
        }
    }

    [Fact]
    public void Generate_PreferredBrand_FiltersProperly_AndRejectsCrossOsBrand()
    {
        var samsung = _generator.Generate(PhoneOsType.Android, seed: 100, preferredBrand: "Samsung");
        Assert.Equal("Samsung", samsung.Brand);

        var pixel = _generator.Generate(PhoneOsType.Android, seed: 100, preferredBrand: "Google");
        Assert.Equal("Google", pixel.Brand);

        Assert.Throws<ArgumentException>(() =>
            _generator.Generate(PhoneOsType.Android, seed: 100, preferredBrand: "Apple"));
        Assert.Throws<ArgumentException>(() =>
            _generator.Generate(PhoneOsType.iOS, seed: 100, preferredBrand: "Samsung"));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData("Auto", "Auto")]
    public void Generate_EmptyOrAutoTimezoneAndLocale_NeverHardcodesUtcOrEnUs(string? tz, string? locale)
    {
        var android = _generator.Generate(PhoneOsType.Android, seed: 7, timezone: tz, locale: locale);
        var ios = _generator.Generate(PhoneOsType.iOS, seed: 7, timezone: tz, locale: locale);

        Assert.Equal(string.Empty, android.Timezone);
        Assert.Equal(string.Empty, android.Locale);
        Assert.Equal(string.Empty, android.Language);
        Assert.Equal(string.Empty, ios.Timezone);
        Assert.Equal(string.Empty, ios.Locale);
        Assert.Equal(string.Empty, ios.Language);
    }

    [Fact]
    public void ValidateConsistency_DetectsCrossOsContamination_InvalidImei_AndHardwareMismatch()
    {
        var android = _generator.Generate(PhoneOsType.Android, seed: 12);
        android.Udid = "00008130-0123456789ABCDEF";
        android.Imei = "123456789012345"; // Invalid Luhn (check digit should be 2)
        android.Chipset = "Apple A17 Pro";
        android.GpuRenderer = "Apple GPU";
        android.WifiMac = android.BluetoothMac;

        var androidErrors = _generator.ValidateConsistency(android);
        Assert.Contains(androidErrors, e => e.Contains("Udid", StringComparison.Ordinal));
        Assert.Contains(androidErrors, e => e.Contains("IMEI", StringComparison.Ordinal));
        Assert.Contains(androidErrors, e => e.Contains("Apple", StringComparison.Ordinal));
        Assert.Contains(androidErrors, e => e.Contains("WifiMac and BluetoothMac", StringComparison.Ordinal));

        var ios = _generator.Generate(PhoneOsType.iOS, seed: 15);
        ios.Imei = LuhnHelper.CompleteImei("35274819123456");
        ios.Idfa = "not-a-uuid";
        ios.ScaleFactor = 2.0;

        var iosErrors = _generator.ValidateConsistency(ios);
        Assert.Contains(iosErrors, e => e.Contains("Imei", StringComparison.Ordinal));
        Assert.Contains(iosErrors, e => e.Contains("Idfa", StringComparison.Ordinal));
        Assert.Contains(iosErrors, e => e.Contains("ScaleFactor", StringComparison.Ordinal));
    }

    [Fact]
    public void JsonRoundTrip_PreservesSpecAndNullSeparation()
    {
        var android = _generator.Generate(PhoneOsType.Android, seed: 55, timezone: "Asia/Ho_Chi_Minh", locale: "vi-VN");
        var parsed = MobileDeviceSpec.FromJson(android.ToJson());

        Assert.Equal(android.Imei, parsed.Imei);
        Assert.Equal("Asia/Ho_Chi_Minh", parsed.Timezone);
        Assert.Equal("vi-VN", parsed.Locale);
        Assert.Equal("vi", parsed.Language);
        Assert.Null(parsed.Udid);
        Assert.Empty(_generator.ValidateConsistency(parsed));
    }
}
