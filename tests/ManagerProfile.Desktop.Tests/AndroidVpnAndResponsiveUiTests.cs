using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Phones;
using ManagerProfile.Core.Security;
using ManagerProfile.Desktop.ViewModels;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Phones;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Desktop.Tests;

public sealed partial class AndroidVpnAndResponsiveUiTests
{
    [Fact]
    public async Task PhoneEditorViewModel_SupportsNetworkModes_OneClickVpn_Warp_DefaultSimOff_AndCloudPhoneBadges()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"ui-phone-vpn-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "ui-phone-vpn.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var protector = new AesGcmSecretProtector(Path.Combine(tempDir, ".secret.key"));
            var vpnRepo = new SqliteVpnProfileRepository(factory, protector);
            var proxyRepo = new SqliteProxyRepository(factory, protector);
            var groupRepo = new SqliteGroupRepository(factory);
            var tagRepo = new SqliteTagRepository(factory);
            var phoneProviders = new SqlitePhoneProviderRepository(factory);
            var phoneRepo = new SqlitePhoneProfileRepository(factory);
            var pathProvider = new ProfileStoragePathProvider(Path.Combine(tempDir, "profiles"));
            var specGen = new MobileDeviceSpecGenerator();
            var phoneManager = new PhoneManagerService(
                phoneProviders,
                phoneRepo,
                proxyRepo,
                groupRepo,
                tagRepo,
                pathProvider,
                specGen,
                [new SimulatedPhoneProvider(pathProvider)],
                vpnProfileRepository: vpnRepo);

            var existingVpn = await vpnRepo.CreateAsync(new VpnProfile
            {
                Name = "Tokyo WG",
                Protocol = VpnProtocolType.WireGuard,
                RawConfigOrUri = "[Interface]\nPrivateKey=AAAA\nAddress=10.0.0.2/32\n[Peer]\nPublicKey=BBBB\nEndpoint=1.2.3.4:51820",
                ServerAddress = "1.2.3.4",
                ServerPort = 51820,
                CountryCode = "JP",
                Timezone = "Asia/Tokyo",
                Locale = "ja-JP",
                Status = VpnStatus.Live,
                LatencyMs = 35,
            });
            var proxy = await proxyRepo.CreateAsync(new ProxyServer
            {
                Name = "VN Proxy",
                ProxyType = ProxyType.Http,
                Host = "103.1.2.3",
                Port = 8080,
                CountryCode = "VN",
            });

            var vaultNotified = 0;
            var autoCfg = new FakeVpnAutoConfigurator(existingVpn);
            var warp = new FakeWarpProvisioner(vpnRepo);

            var cloudPhonesVm = new CloudPhonesViewModel(
                phoneManager,
                specGen,
                proxyRepo,
                groupRepo,
                tagRepo,
                providerRepository: phoneProviders,
                vpnProfileRepository: vpnRepo,
                vpnAutoConfigurator: autoCfg,
                warpProvisioner: warp,
                onVpnVaultChanged: () =>
                {
                    vaultNotified++;
                    return Task.CompletedTask;
                });

            var editor = cloudPhonesVm.Editor;
            await editor.OpenForCreateAsync(PhoneOsType.Android);
            Assert.True(editor.IsNetworkDirect);
            Assert.False(editor.UseSimulatedSim);
            Assert.False(editor.IsSimAdvancedExpanded);
            Assert.True(editor.CanSave);

            // Fail-closed: VPN selected without choosing a VPN profile disables Save.
            editor.SelectNetworkVpnCommand.Execute(null);
            Assert.True(editor.IsNetworkVpn);
            Assert.True(editor.HasVpnError);
            Assert.False(editor.CanSave);

            // 1-click Auto Configure VPN selects live VPN & syncs timezone/locale.
            await editor.AutoConfigureVpnOneClickCommand.ExecuteAsync(null);
            Assert.Equal(existingVpn.Id, editor.SelectedVpnOption?.Value);
            Assert.Equal("Asia/Tokyo", editor.Timezone);
            Assert.Equal("ja-JP", editor.Locale);
            Assert.False(editor.HasVpnError);
            Assert.True(editor.CanSave);

            // 1-click Dedicated WARP provisions new encrypted VPN & notifies Kho VPN.
            await editor.CreateDedicatedWarpVpnCommand.ExecuteAsync(null);
            Assert.Equal(1, warp.Calls);
            Assert.Equal(1, vaultNotified);
            Assert.NotEqual(existingVpn.Id, editor.SelectedVpnOption?.Value);
            var createdWarpId = editor.SelectedVpnOption!.Value!.Value;

            editor.Name = "Android VPN Phone";
            await editor.SaveCommand.ExecuteAsync(null);
            Assert.False(editor.IsOpen);

            // Create Proxy & Direct phones to verify badges in CloudPhonesViewModel.
            await phoneManager.CreateAsync(new CreatePhoneProfileRequest
            {
                Name = "Android Proxy Phone",
                OsType = PhoneOsType.Android,
                NetworkMode = ProfileNetworkMode.Proxy,
                ProxyId = proxy.Id,
            });
            await phoneManager.CreateAsync(new CreatePhoneProfileRequest
            {
                Name = "Android Direct Phone",
                OsType = PhoneOsType.Android,
                NetworkMode = ProfileNetworkMode.Direct,
            });

            await cloudPhonesVm.LoadAsync();
            var vpnRow = cloudPhonesVm.PagedRows.Single(r => r.Name == "Android VPN Phone");
            var proxyRow = cloudPhonesVm.PagedRows.Single(r => r.Name == "Android Proxy Phone");
            var directRow = cloudPhonesVm.PagedRows.Single(r => r.Name == "Android Direct Phone");

            Assert.True(vpnRow.IsNetworkVpn);
            Assert.Contains("VPN [WG - US]", vpnRow.NetworkBadgeText, StringComparison.Ordinal);
            Assert.True(proxyRow.IsNetworkProxy);
            Assert.Equal("Proxy [VN]", proxyRow.NetworkBadgeText);
            Assert.True(directRow.IsNetworkDirect);
            Assert.Equal("Trực tiếp", directRow.NetworkBadgeText);

            // Edit round-trip preserves NetworkMode, VpnProfileId, UseSimulatedSim.
            await editor.OpenForEditAsync(vpnRow.Model);
            Assert.True(editor.IsNetworkVpn);
            Assert.Equal(createdWarpId, editor.SelectedVpnOption?.Value);
            Assert.False(editor.UseSimulatedSim);
        }
        finally
        {
            factory.ClearPools();
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ProxiesViewModel_SingleRowCheckCommand_UpdatesStatus()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"ui-proxy-check-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "pc.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var proxyRepo = new SqliteProxyRepository(factory);
            var groupRepo = new SqliteGroupRepository(factory);
            var profileRepo = new SqliteProfileRepository(factory);
            var proxy = await proxyRepo.CreateAsync(new ProxyServer
            {
                ProxyType = ProxyType.Socks5,
                Host = "8.8.8.8",
                Port = 1080,
                Status = ProxyStatus.Unknown,
            });

            var vm = new ProxiesViewModel(proxyRepo, groupRepo, profileRepo, new FakeProxyChecker(proxyRepo));
            await vm.LoadAsync();
            var row = Assert.Single(vm.Proxies);
            await row.CheckCommand.ExecuteAsync(null);
            Assert.True(row.IsOnline);
            Assert.Equal("VN", row.CountryCode);
            Assert.Equal(28, row.LatencyMs);
        }
        finally
        {
            factory.ClearPools();
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void PhoneEditorDrawer_AndAllMainTables_PassResponsiveLayout_Theme_AndIconGuards()
    {
        var desktopDir = FindDesktopDirectory();
        var viewsDir = Path.Combine(desktopDir, "Views");
        var colorAttrRegex = HardcodedColorAttributeRegex();

        // 1. PhoneEditorDrawer 3-row Grid, isolated ScrollViewer bottom padding, sticky footer ZIndex, Bootstrap rows, VPN + SIM expander.
        var drawerPath = Path.Combine(viewsDir, "PhoneEditorDrawer.axaml");
        var drawerXml = File.ReadAllText(drawerPath);
        var drawerDoc = XDocument.Parse(drawerXml);

        Assert.Contains("RowDefinitions=\"Auto,*,Auto\"", drawerXml, StringComparison.Ordinal);
        var scrollViewer = drawerDoc.Descendants().First(e => e.Name.LocalName == "ScrollViewer" && e.Attribute("Name")?.Value == "PhoneEditorScrollViewer" || e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "PhoneEditorScrollViewer"));
        Assert.Equal("Auto", scrollViewer.Attribute("VerticalScrollBarVisibility")?.Value);
        Assert.Equal("Disabled", scrollViewer.Attribute("HorizontalScrollBarVisibility")?.Value);
        Assert.Equal("20,16,20,28", scrollViewer.Attribute("Padding")?.Value);
        var scrollZ = int.Parse(scrollViewer.Attribute("ZIndex")?.Value ?? "0", CultureInfo.InvariantCulture);

        var stickyFooter = drawerDoc.Descendants()
            .First(e => e.Name.LocalName == "Border" && e.Attribute("Grid.Row")?.Value == "2" && e.Attribute("ZIndex") is not null);
        var footerZ = int.Parse(stickyFooter.Attribute("ZIndex")!.Value, CultureInfo.InvariantCulture);
        Assert.True(footerZ > scrollZ, "Sticky footer ZIndex must exceed ScrollViewer ZIndex.");

        Assert.DoesNotContain("ColumnDefinitions=\"Auto,*,Auto,Auto,190,Auto\"", drawerXml, StringComparison.Ordinal);
        Assert.Contains("ColumnDefinitions=\"Auto,*,Auto,Auto\"", drawerXml, StringComparison.Ordinal);
        Assert.Contains("Tự cấu hình VPN (1 chạm)", drawerXml, StringComparison.Ordinal);
        Assert.Contains("Tạo WARP mới (1 chạm)", drawerXml, StringComparison.Ordinal);
        Assert.Contains("Bật mô phỏng SIM (Nâng cao)", drawerXml, StringComparison.Ordinal);
        Assert.Contains("Tùy chỉnh nâng cao (SIM mô phỏng &amp; GPS)", drawerXml, StringComparison.Ordinal);

        // 2. CloudPhonesView hosts PhoneEditorDrawer with explicit ZIndex.
        var cloudPhonesXml = File.ReadAllText(Path.Combine(viewsDir, "CloudPhonesView.axaml"));
        Assert.Contains("PhoneEditorDrawer DataContext=\"{Binding Editor}\" ZIndex=\"30\"", cloudPhonesXml, StringComparison.Ordinal);

        // 3. Audit every DataGrid across the 5 main views for disabled horizontal scroll, width budget <= 736px, and zero hardcoded colors / PathIcon.
        string[] auditedViews =
        [
            "ProfilesDashboardView.axaml",
            "CloudPhonesView.axaml",
            "ProxiesView.axaml",
            "ExtensionsView.axaml",
            "AutomationView.axaml",
            "PhoneEditorDrawer.axaml",
        ];

        foreach (var fileName in auditedViews)
        {
            var path = Path.Combine(viewsDir, fileName);
            var content = File.ReadAllText(path);
            Assert.DoesNotContain("<PathIcon", content, StringComparison.Ordinal);
            Assert.False(colorAttrRegex.IsMatch(content), $"Hardcoded color found in {fileName}");

            var doc = XDocument.Parse(content);
            var grids = doc.Descendants().Where(e => e.Name.LocalName == "DataGrid").ToArray();
            if (fileName != "PhoneEditorDrawer.axaml")
            {
                Assert.NotEmpty(grids);
            }

            foreach (var grid in grids)
            {
                Assert.Equal("Disabled", grid.Attribute("ScrollViewer.HorizontalScrollBarVisibility")?.Value);
                var cols = grid.Descendants().Where(e => e.Name.LocalName is "DataGridTemplateColumn" or "DataGridTextColumn").ToArray();
                double totalMinWidth = 0;
                foreach (var col in cols)
                {
                    var minAttr = col.Attribute("MinWidth")?.Value;
                    if (double.TryParse(minAttr, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedMin))
                    {
                        totalMinWidth += parsedMin;
                    }
                    else
                    {
                        var widthAttr = col.Attribute("Width")?.Value ?? string.Empty;
                        if (double.TryParse(widthAttr, NumberStyles.Float, CultureInfo.InvariantCulture, out var fixedWidth))
                        {
                            totalMinWidth += fixedWidth;
                        }
                    }
                }

                Assert.True(totalMinWidth <= 736, $"{fileName} DataGrid min width sum {totalMinWidth}px exceeds 1024px viewport budget (736px).");
            }
        }

        // Verify Action columns exist explicitly on primary views.
        Assert.Contains("Header=\"Hành động\"", File.ReadAllText(Path.Combine(viewsDir, "ProfilesDashboardView.axaml")), StringComparison.Ordinal);
        Assert.Contains("Header=\"Hành động\"", cloudPhonesXml, StringComparison.Ordinal);
        var proxiesXml = File.ReadAllText(Path.Combine(viewsDir, "ProxiesView.axaml"));
        Assert.Equal(2, Regex.Matches(proxiesXml, "Header=\"Hành động\"").Count);
        Assert.Contains("Header=\"Hành động\"", File.ReadAllText(Path.Combine(viewsDir, "ExtensionsView.axaml")), StringComparison.Ordinal);
        Assert.Contains("Header=\"Hành động\"", File.ReadAllText(Path.Combine(viewsDir, "AutomationView.axaml")), StringComparison.Ordinal);

        // 4. Verify layered Light & Dark palettes in ThemeResources.axaml (AppBgBrush != SidebarBgBrush != CardBrush).
        var themeDoc = XDocument.Parse(File.ReadAllText(Path.Combine(desktopDir, "Styles", "ThemeResources.axaml")));
        foreach (var themeKey in new[] { "Light", "Dark" })
        {
            var dict = themeDoc.Descendants()
                .First(e => e.Name.LocalName == "ResourceDictionary" && e.Attributes().Any(a => a.Name.LocalName == "Key" && a.Value == themeKey));
            var brushes = dict.Elements()
                .Where(e => e.Name.LocalName == "SolidColorBrush")
                .ToDictionary(
                    e => e.Attributes().First(a => a.Name.LocalName == "Key").Value,
                    e => e.Attribute("Color")?.Value ?? string.Empty);

            Assert.NotEqual(brushes["AppBgBrush"], brushes["SidebarBgBrush"]);
            Assert.NotEqual(brushes["SidebarBgBrush"], brushes["CardBrush"]);
            Assert.NotEqual(brushes["AppBgBrush"], brushes["CardBrush"]);
        }
    }

    private static string FindDesktopDirectory()
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(typeof(AndroidVpnAndResponsiveUiTests).Assembly.Location)!);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "ManagerProfile.Desktop");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate src/ManagerProfile.Desktop.");
    }

    [GeneratedRegex(@"(?:Background|Foreground|BorderBrush|Fill|Stroke)\s*=\s*""#[0-9A-Fa-f]{3,8}""")]
    private static partial Regex HardcodedColorAttributeRegex();

    private sealed class FakeVpnAutoConfigurator(VpnProfile liveVpn) : IVpnAutoConfigurator
    {
        public Task<VpnAutoConfigureResult> AutoConfigureForProfileAsync(
            bool preferExistingLive = true,
            bool runLiveCheck = true,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new VpnAutoConfigureResult(true, liveVpn, CreatedNew: false, $"Đã chọn: {liveVpn.Name}", null, null));
    }

    private sealed class FakeWarpProvisioner(IVpnProfileRepository vpnRepo) : ICloudflareWarpProvisioner
    {
        public int Calls { get; private set; }

        public async Task<VpnProvisionResult> ProvisionAsync(
            string? name = null,
            string? licenseKey = null,
            Guid? providerId = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            var created = await vpnRepo.CreateAsync(new VpnProfile
            {
                Name = name ?? "WARP Auto",
                Protocol = VpnProtocolType.WireGuard,
                RawConfigOrUri = "[Interface]\nPrivateKey=CCCC\nAddress=172.16.0.2/32\n[Peer]\nPublicKey=DDDD\nEndpoint=162.159.192.6:2408",
                ServerAddress = "162.159.192.6",
                ServerPort = 2408,
                CountryCode = "US",
                Timezone = "America/New_York",
                Locale = "en-US",
                Status = VpnStatus.Live,
            }, cancellationToken);
            return new VpnProvisionResult(true, created, "dev-123", null);
        }
    }

    private sealed class FakeProxyChecker(IProxyRepository repo) : IProxyCheckerService
    {
        public Task<ProxyCheckResult> CheckAsync(ProxyServer proxy, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProxyCheckResult(true, 28, "103.5.5.5", "VN", "Asia/Ho_Chi_Minh", "vi-VN", null, DateTimeOffset.UtcNow));

        public async Task<ProxyCheckResult> CheckAndUpdateAsync(ProxyServer proxy, CancellationToken cancellationToken = default)
        {
            var res = await CheckAsync(proxy, cancellationToken);
            proxy.Status = ProxyStatus.Online;
            proxy.LatencyMs = res.LatencyMs;
            proxy.LastIp = res.ExitIp;
            proxy.CountryCode = res.CountryCode;
            proxy.Timezone = res.Timezone;
            proxy.Locale = res.Locale;
            await repo.UpdateAsync(proxy, cancellationToken);
            return res;
        }

        public Task<ProxyRotateResult> RotateIpAsync(Guid proxyId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
