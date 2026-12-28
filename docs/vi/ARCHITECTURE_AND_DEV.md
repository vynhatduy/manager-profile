# Tài liệu Kiến trúc & Hướng dẫn Phát triển (`ManagerProfile`)

Tài liệu mô tả kiến trúc thực tế theo `ManagerProfile.sln`, các file `.csproj`, `src/ManagerProfile.Desktop/Services/AppServices.cs`, `src/ManagerProfile.Node/Program.cs`, các interface cốt lõi và bộ test kiểm tra quy chuẩn trong `tests/`.

> **Ngôn ngữ:** [English](../en/ARCHITECTURE_AND_DEV.md) | **Tiếng Việt**
>
> **Liên kết nhanh:** [README.vi.md](../../README.vi.md) · [Tham chiếu REST API](API_REFERENCE.md) · [Vận hành & Xử lý Sự cố](MAINTENANCE_AND_OPS.md) · [Hướng dẫn Đóng gói & Phát hành](RELEASE_GUIDE.md)

---

## 1. Kiến trúc Modular Monolith (9 Project)

Solution `ManagerProfile.sln` gồm **6 project production** và **3 project test**, tuân thủ hướng phụ thuộc một chiều từ ngoài vào `ManagerProfile.Core`:

```text
+-----------------------------------+      +------------------------------------+
|      ManagerProfile.Desktop       |      |        ManagerProfile.Node         |
|  (WinExe, Avalonia 11.3.11 GUI)   |      |  (Exe, Headless VPS Daemon, 0 X11) |
+---+-------+-----------+-------+---+      +----+-------+-----------+-------+---+
    |       |           |       |               |       |           |       |
    |       |           |       v               v       |           |       |
    |       |           |   +-----------------------+   |           |       |
    |       |           +-->|  ManagerProfile.Api   |<--+           |       |
    |       |               | (Kestrel Minimal API) |               |       |
    |       |               +-----------+-----------+               |       |
    |       |                           |                           |       |
    |       v                           v                           |       |
    |   +-------------------------------------------+               |       |
    |   |      ManagerProfile.Infrastructure        |<--------------+       |
    |   | (SQLite, SharpCompress, SSH.NET, Redroid, |                       |
    |   |  CloudSync, ProxyBridge, CDP, Launcher)   |                       |
    |   +---------+-----------------------+---------+                       |
    |             |                       |                                 |
    v             |                       v                                 |
+-----------------+---+             +-----+-------------------+             |
| ManagerProfile.Core |<------------| ManagerProfile.Platform |<------------+
| (Pure .NET 8 BCL,   |             | (Win32 Job/Hook/Tiling, |
|  Entities/Models/   |             |  POSIX pgid/setsid,     |
|  Interfaces/Rules)  |             |  Linux /proc reader)    |
+---------------------+             +-------------------------+

Test projects:
  ManagerProfile.Core.Tests    --> Core
  ManagerProfile.Infra.Tests   --> Core, Infrastructure, Api  (+ InternalsVisibleTo: Platform, Infra, Api)
  ManagerProfile.Desktop.Tests --> Core, Infrastructure, Desktop
```

### Vai trò & Phụ thuộc NuGet chính

| Project | Output | Package / Framework tham chiếu chính |
| :--- | :--- | :--- |
| `ManagerProfile.Core` | Library | Thuần .NET 8 BCL (`0` package ngoài). Chứa Entities, Enums, Models, Interfaces, Fingerprint generator, Mobile device spec generator (`LuhnHelper`, `MobileDevicePresets`), `CronExpression`, `WindowLayoutCalculator`, `ProfileArchiveExcludeRules`, `EntityValidator`. |
| `ManagerProfile.Platform` | Library | Thuần .NET 8 BCL + `Core`. Cô lập toàn bộ OS interop qua `OperatingSystem.IsWindows()/IsMacOS()/IsLinux()` (`DefaultBrowserPaths`, `WindowsJobObjectProcessManager`, `PosixProcessGroupManager`, `LinuxProcMemoryReader`, `MacOsProcessMemoryReader`, `WindowManagerFactory`, `WindowSynchronizerFactory`, `LinuxX11Native`/`LinuxX11InputHook`/`LinuxX11InputDispatcher`, `MacOsInputNative`/`MacOsInputHook`/`MacOsInputDispatcher`). |
| `ManagerProfile.Infrastructure` | Library | `Microsoft.Data.Sqlite` (`8.0.*`), `SharpCompress` (`0.50.12`), `SSH.NET` (`2026.0.0`) + `Core`, `Platform`. Bao gồm repositories (`V001`–`V009`), `ProfileBulkTransferService`, `ProfileCacheCleanerService`, `ProxyAutoAssignService`, `BatchAutomationRunner`, `DiagnosticsService`, `GitHubReleaseUpdateService`. |
| `ManagerProfile.Api` | Library | `FrameworkReference: Microsoft.AspNetCore.App` + `Core`, `Infrastructure`. |
| `ManagerProfile.Desktop` | `WinExe` | `Avalonia` / `Desktop` / `Themes.Fluent` / `Fonts.Inter` / `Controls.DataGrid` (`11.3.11`), `CommunityToolkit.Mvvm` (`8.4.2`) + `Core`, `Infrastructure`, `Platform`, `Api`. |
| `ManagerProfile.Node` | `Exe` | `FrameworkReference: Microsoft.AspNetCore.App` + `Core`, `Platform`, `Infrastructure`, `Api`. **Không tham chiếu Avalonia/X11.** |

*(Ghi chú: Toàn bộ project dùng `<TargetFramework>net8.0</TargetFramework>`, `<Nullable>enable</Nullable>`, `<ImplicitUsings>enable</ImplicitUsings>`, `<Deterministic>true</Deterministic>` trong `Directory.Build.props`.)*

---

## 2. Các Luồng Lõi Quan trọng

### 2.1 Luồng Start / Stop Antidetect Browser

```text
Start:
  Dashboard / POST /api/v1/profiles/{id}/start
    --> BrowserDependencyService.EnsureReadyAsync(profile)
          (check DB core usable -> rescan system browsers -> download/verify SHA-256/extract via CoreManager)
    --> ChromiumLauncher.LaunchAsync(request)
          1. Validate BrowserCore.EngineType == Profile.BrowserEngine & block system browser config dir
          2. Allocate debug port (DebugPortAllocator)
          3. If Proxy != Direct -> LocalProxyBridge.StartAsync(proxy) (HTTP/HTTPS/SOCKS5 ATYP=0x03)
          4. Build flags (ChromiumArgumentBuilder: isolation, RAM preset, Brave/Edge/PortableChromium C++ flags)
          5. ProcessManagerFactory.Create().Start(...) (Win32 Job Object / POSIX setsid pgid + CPU priority/RAM limit)
          6. CdpClient.WaitForEndpointAsync + ConnectAsync (127.0.0.1:<debugPort>/json/version)
          7. ApplyEmulationOverridesAsync (Timezone/Locale if non-Auto; UA override only if matching real binary major)
          8. ApplyBlockedUrlsAsync (Network.setBlockedURLs if configured)
          9. Mark Running in SQLite & start PeriodicTimer auto-purge (if enabled)

Stop:
  StopAsync(profileId)  (hoặc process thoát bất ngờ)
    --> Cancel auto-purge timer
    --> CdpClient.CloseAsync
    --> ProcessHandle.StopAsync (terminate cả cây tiến trình con qua Job Object / killpg SIGTERM->SIGKILL)
    --> LocalProxyBridgeSession.StopAsync (đóng socket & port loopback)
    --> Release debug port & mark Stopped in SQLite
```

### 2.2 Luồng Start / Stop Cloud Phone

```text
Start:
  CloudPhonesViewModel / POST /api/v1/phones/{id}/start
    --> PhoneManagerService.StartAsync(phoneId)
          1. Resolve PhoneProviderConfig -> IPhoneProvider (Simulated / RedroidDocker / Stage2Stub)
          2. Load ProxyServer (if ProxyId != null)
          3. provider.StartAsync(phone, PhoneStartRequest)
               - Simulated: load/init phones/<id>/state.json, sim://127.0.0.1/<id>
               - RedroidDocker: validate Android-only -> pull image (AutoPullImage) -> allocate ADB port
                 -> docker run (GPU /dev/dri auto, RamMode limits, mount phones/<id>/data:/data)
                 -> poll getprop sys.boot_completed == 1 -> disable animation scales (Balanced/UltraLowRam)
                 -> apply proxy (direct or LocalProxyBridge via host.docker.internal)
          4. Persist Status = Running & LastStartedAtUtc in SQLite
          5. InstallPendingBootstrapAppsAsync:
               - Check InstalledBootstrapApps (skip already installed)
               - RedroidDocker: PhoneAppPackageManager (local -> version cache -> shared store -> HTTP w/ PK magic check)
                 -> docker cp + pm install -r (or split APK pm install-create/write/commit)
               - Record success; catch & translate error (never abort phone session) -> emit BootstrapProgressChanged

Stop:
  PhoneManagerService.StopAsync(phoneId)
    --> ScrcpyLauncher.CloseAsync(phoneId) (kill scrcpy + adb disconnect)
    --> provider.StopAsync(phoneId) (docker stop -t 5 && rm -f, giữ nguyên /data; dispose proxy bridge & release port)
    --> Persist Status = Stopped
```

### 2.3 Luồng Cloud Sync (`CloudSyncService`)

```text
PushProfileAsync(profileId, forceUnlock):
  1. Block if profile đang chạy
  2. Acquire lease lock: locks/<profileId>.lock.json (kiểm tra hết hạn/machine_id + read-after-write verify)
  3. Start background lease renewal loop (chu kỳ = LeaseDuration / 3, tối thiểu 5s)
  4. ProfileArchiveService.ArchiveProfileAsync -> .tar.gz loại bỏ Cache/Code Cache/GPUCache/GrShaderCache/
     DawnCache/ShaderCache/Crashpad/Service Worker/CacheStorage/Singleton* + ghi .managerprofile-manifest.json
  5. Upload profiles/<profileId>.tar.gz và profiles/<profileId>.meta.json qua ICloudStorageProvider
  6. Stop renewal loop, release lock (chỉ xóa nếu trùng LockToken), dọn .tmp/

PullProfileAsync(profileId, forceUnlock):
  1..3 giống Push (operation = "pull")
  4. Đọc .meta.json, xác minh khớp BrowserEngineType
  5. Tải .tar.gz, xác minh ArchiveSha256 & giải nén vào user-data-dir
  6. Release lock & dọn .tmp/
```

---

## 3. Hướng dẫn Mở rộng theo Adapter / Plugin Pattern

### 3.1 Thêm một `IPhoneProvider` mới (ví dụ Box ADB thật, iOS Box, Cloud API)

1. **Khởi tạo enum/capabilities (nếu cần loại mới):**
   - Dùng sẵn `PhoneProviderType.LocalAdbBox` / `LocalIosBox` / `CloudApi` / `CustomHttp` (đã seed sẵn GUID cố định trong `BuiltInPhoneProviders`), hoặc thêm giá trị mới vào `PhoneProviderType` + cập nhật `PhoneProviderCapabilities.ForProviderType(...)` và tạo SQLite Migration mới `V008...`.
2. **Triển khai `IPhoneProvider`** (trong `src/ManagerProfile.Infrastructure/Phones/`):
   - Triển khai đầy đủ các method của `src/ManagerProfile.Core/Interfaces/IPhoneInterfaces.cs`: `TestConnectionAsync`, `StartAsync`, `StopAsync`, `RebootAsync`, `GetTelemetryAsync`, `ListAppsAsync`, `InstallAppAsync`, `UninstallAppAsync`, `SendInputAsync`, `CaptureScreenAsync`, `GetEventLogAsync`.
   - Khai báo đúng `ProviderType`, `SupportedOs`, và `Capabilities`.
   - Mọi lệnh CLI ngoài nên đi qua `IExternalCommandRunner` (`ArgumentList`, chống shell injection, hỗ trợ stdout binary).
3. **Đăng ký DI:**
   - Trong `src/ManagerProfile.Desktop/Services/AppServices.cs`: thay `Stage2StubPhoneProvider` tương ứng (hoặc bổ sung) vào mảng `phoneProviders` truyền vào `new PhoneManagerService(...)`.
   - Trong `src/ManagerProfile.Node/Program.cs`: đăng ký tương tự vào `phoneProviderAdapters` để daemon headless cũng dùng được.
4. **Cập nhật UI trạng thái sẵn sàng (nếu cần):** cập nhật `PhoneProviderItemViewModel.IsReady` để badge hiển thị `"Sẵn sàng"` thay vì `"Giai đoạn 2"`.
5. **Viết unit/integration test** giả lập `IExternalCommandRunner` hoặc `HttpMessageHandler` trong `tests/ManagerProfile.Infra.Tests/` (không phụ thuộc mạng hay phần cứng thật).

### 3.2 Thêm một `ICloudStorageProvider` mới

1. Thêm giá trị mới vào enum `CloudStorageProviderKind` trong `src/ManagerProfile.Core/Models/CloudSyncModels.cs` (cùng các key `AppSettings` và validation trong `CloudSyncSettings.Validate`).
2. Triển khai `ICloudStorageProvider` (`src/ManagerProfile.Core/Interfaces/ICloudStorageProvider.cs`): `PutObjectAsync`, `GetObjectAsync`, `HeadObjectAsync`, `DeleteObjectAsync`, `ListObjectsAsync`, `TestConnectionAsync`, `DisposeAsync`.
3. Đăng ký nhánh mới trong `CloudStorageProviderFactory.Create(CloudSyncSettings)` (`src/ManagerProfile.Infrastructure/CloudSync/CloudStorageProviderFactory.cs`).
4. Cập nhật `CloudSyncService.LoadSettingsAsync`/`SaveSettingsAsync`, `SettingsViewModel` và `SettingsView.axaml`.

### 3.3 Tùy biến nguồn tải Browser & Bootstrap Apps (không cần sửa code)

- **Ghi đè danh mục trình duyệt:** lưu JSON mảng `BrowserDependencyEntry` vào `AppSettings` key `dependencies.catalog_override_json`, hoặc ghi đè từng engine/runtime qua `dependencies.<engine>.<rid>.url` (kèm `.sha256`, `.version`, `.format`, `.kind`, `.executable`).
- **Ghi đè danh mục Cloud Phone apps:** lưu JSON mảng `PhoneAppCatalogItem` vào `AppSettings` key `phones.app_catalog_override`.

---

## 4. Quy chuẩn Phát triển & Kiểm thử

### 4.1 Build & Test trong Docker (Không cài `.NET SDK` trên host)

Container `dotnet` (xem `docker-compose.yml` và `docker/Dockerfile.dotnet`) chạy dưới non-root UID/GID mặc định `1000:1000` và lưu cache NuGet vào named volume `nuget-cache` để giữ nguyên quyền sở hữu `bin/`/`obj/` cho user hiện tại:

```bash
# Build toàn bộ solution (Release, bắt buộc 0 Warning / 0 Error)
docker compose run --rm dotnet dotnet build ManagerProfile.sln -c Release -warnaserror

# Chạy toàn bộ Unit & Integration Tests (không cần X11)
docker compose run --rm dotnet dotnet test ManagerProfile.sln -c Release --no-build

# Hoặc chạy từng project test
docker compose run --rm dotnet dotnet test tests/ManagerProfile.Core.Tests -c Release --no-build
docker compose run --rm dotnet dotnet test tests/ManagerProfile.Infra.Tests -c Release --no-build
docker compose run --rm dotnet dotnet test tests/ManagerProfile.Desktop.Tests -c Release --no-build
```

> **Kiểm thử offline:** Các bài test không phụ thuộc Internet hay Docker daemon thật (dùng mock HTTP server, SQLite tạm, fake `IExternalCommandRunner`).

### 4.2 Quy chuẩn Giao diện Avalonia (có Automated Guard Tests)

Các quy chuẩn sau được **kiểm tra tự động** trong `ManagerProfile.Desktop.Tests` và bắt buộc tuân thủ ở mọi thay đổi UI mới:

1. **0% Web / WebView:** toàn bộ UI dùng Avalonia v11+ native Skia.
2. **Compiled Bindings bắt buộc:** `ManagerProfile.Desktop.csproj` bật `<AvaloniaUseCompiledBindingsByDefault>true</AvaloniaUseCompiledBindingsByDefault>` — mọi `DataTemplate` và View phải khai báo `x:DataType`.
3. **`ZERO_HARDCODED_COLORS`:** không gán mã màu hex trực tiếp (`#...`) cho `Background`, `Foreground`, `BorderBrush`, `Fill`, `Stroke` trong `App.axaml` và mọi file `Views/*.axaml` *(ngoại trừ `BoxShadow`)*. Luôn dùng `{DynamicResource ...}` từ `src/ManagerProfile.Desktop/Styles/ThemeResources.axaml` để hỗ trợ đồng bộ cả **Light** và **Dark** theme. Kiểm tra bởi `Task50UiAlignmentValidationTests`.
4. **`AppIcon` / `AppIconCatalog` (không dùng `<PathIcon>`):** Avalonia `PathIcon` chỉ fill nên sẽ làm mọi line icon biến thành khối đen đặc. Mọi icon vector trong `Views/*.axaml` phải đi qua `<controls:AppIcon Data="{x:Static vm:AppIconCatalog.<Tên>}" />`. Kiểm tra bởi `Task49IconStrokeTests.NoView_UsesPathIconForCatalogGeometry`.
5. **Căn chỉnh input & `NumericUpDown` nằm ngang:** mọi `NumericUpDown` phải có `Minimum`, `Maximum`, `ClipValueToMinMax="True"`, `AllowSpin="True"`. Style toàn cục trong `App.axaml` giữ `MinHeight="36"`, `VerticalContentAlignment="Center"`, template `NumericUpDown` dạng `[ giá trị | − | + ]`. Kiểm tra bởi `Task50UiAlignmentValidationTests`.
6. **Cô lập OS Interop:** mọi P/Invoke (Win32, POSIX, Linux `/proc`) chỉ đặt trong `ManagerProfile.Platform` và rào bằng `OperatingSystem.IsWindows()` / `IsMacOS()` / `IsLinux()` để biên dịch sạch trên cả 3 hệ điều hành.
