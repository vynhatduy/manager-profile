# Architecture & Developer Guide (`ManagerProfile`)

> **Language:** **English** | [Tiếng Việt](../vi/ARCHITECTURE_AND_DEV.md)
>
> **Quick Links:** [README.md](../../README.md) · [REST API Reference](API_REFERENCE.md) · [Maintenance & Troubleshooting](MAINTENANCE_AND_OPS.md) · [Release Guide](RELEASE_GUIDE.md)

This guide documents the implemented architecture across `ManagerProfile.sln`, all `.csproj` files, `src/ManagerProfile.Desktop/Services/AppServices.cs`, `src/ManagerProfile.Node/Program.cs`, core interfaces, and automated guard tests in `tests/`.

---

## 1. Modular Monolith Architecture (9 Projects)

`ManagerProfile.sln` contains **6 production projects** and **3 test projects**, with strict inward dependencies toward `ManagerProfile.Core`:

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

### Project Responsibilities & Key Dependencies

| Project | Output | Primary Dependencies |
| :--- | :--- | :--- |
| `ManagerProfile.Core` | Library | Pure .NET 8 BCL (zero external packages). Entities, enums, models, interfaces, deterministic fingerprint generator, mobile spec generator (`LuhnHelper`, `MobileDevicePresets`), `CronExpression`, `WindowLayoutCalculator`, `ProfileArchiveExcludeRules`, `EntityValidator`. |
| `ManagerProfile.Platform` | Library | Pure .NET 8 BCL + `Core`. Wraps all OS interop behind `OperatingSystem.IsWindows()/IsMacOS()/IsLinux()` (`DefaultBrowserPaths`, `WindowsJobObjectProcessManager`, `PosixProcessGroupManager`, `LinuxProcMemoryReader`, `MacOsProcessMemoryReader`, `WindowManagerFactory`, `WindowSynchronizerFactory`, `LinuxX11Native`/`LinuxX11InputHook`/`LinuxX11InputDispatcher`, `MacOsInputNative`/`MacOsInputHook`/`MacOsInputDispatcher`). |
| `ManagerProfile.Infrastructure` | Library | `Microsoft.Data.Sqlite` (`8.0.*`), `SharpCompress` (`0.50.12`), `SSH.NET` (`2026.0.0`) + `Core`, `Platform`. Includes repositories (`V001`–`V009`), `ProfileBulkTransferService`, `ProfileCacheCleanerService`, `ProxyAutoAssignService`, `BatchAutomationRunner`, `DiagnosticsService`, `GitHubReleaseUpdateService`. |
| `ManagerProfile.Api` | Library | `FrameworkReference: Microsoft.AspNetCore.App` + `Core`, `Infrastructure`. |
| `ManagerProfile.Desktop` | `WinExe` | `Avalonia` / `Desktop` / `Themes.Fluent` / `Fonts.Inter` / `Controls.DataGrid` (`11.3.11`), `CommunityToolkit.Mvvm` (`8.4.2`) + `Core`, `Infrastructure`, `Platform`, `Api`. |
| `ManagerProfile.Node` | `Exe` | `FrameworkReference: Microsoft.AspNetCore.App` + `Core`, `Platform`, `Infrastructure`, `Api`. **Zero Avalonia/X11 dependencies.** |

*(All projects share `<TargetFramework>net8.0</TargetFramework>`, `<Nullable>enable</Nullable>`, `<ImplicitUsings>enable</ImplicitUsings>`, and `<Deterministic>true</Deterministic>` from `Directory.Build.props`.)*

---

## 2. Core Execution Flows

### 2.1 Browser Start / Stop Flow

```text
Start:
  Dashboard / POST /api/v1/profiles/{id}/start
    --> BrowserDependencyService.EnsureReadyAsync(profile)
          (check usable DB core -> rescan system browsers -> download/SHA-256/extract via CoreManager)
    --> ChromiumLauncher.LaunchAsync(request)
          1. Assert BrowserCore.EngineType == Profile.BrowserEngine & reject system browser config dirs
          2. Allocate debugging port (DebugPortAllocator)
          3. If Proxy != Direct -> LocalProxyBridge.StartAsync(proxy) (HTTP/HTTPS/SOCKS5 ATYP=0x03)
          4. Build flags (ChromiumArgumentBuilder: isolation, RAM preset, Brave/Edge/PortableChromium flags)
          5. ProcessManagerFactory.Create().Start(...) (Win32 Job Object / POSIX setsid pgid + CPU/RAM limits)
          6. CdpClient.WaitForEndpointAsync + ConnectAsync (127.0.0.1:<debugPort>/json/version)
          7. ApplyEmulationOverridesAsync (Timezone/Locale if non-Auto; UA override only if matching real binary major)
          8. ApplyBlockedUrlsAsync (Network.setBlockedURLs when configured)
          9. Persist Running in SQLite & start PeriodicTimer auto-purge (when enabled)

Stop:
  StopAsync(profileId)  (or unexpected exit event)
    --> Cancel auto-purge timer
    --> CdpClient.CloseAsync
    --> ProcessHandle.StopAsync (terminate full process tree via Job Object / killpg SIGTERM->SIGKILL)
    --> LocalProxyBridgeSession.StopAsync (close sockets & loopback listener)
    --> Release debugging port & persist Stopped in SQLite
```

### 2.2 Cloud Phone Start / Stop Flow

```text
Start:
  CloudPhonesViewModel / POST /api/v1/phones/{id}/start
    --> PhoneManagerService.StartAsync(phoneId)
          1. Resolve PhoneProviderConfig -> IPhoneProvider (Simulated / RedroidDocker / Stage2Stub)
          2. Load ProxyServer (if ProxyId != null)
          3. provider.StartAsync(phone, PhoneStartRequest)
               - Simulated: load/init phones/<id>/state.json, sim://127.0.0.1/<id>
               - RedroidDocker: enforce Android-only -> pull image (AutoPullImage) -> allocate ADB port
                 -> docker run (GPU /dev/dri auto, RamMode caps, mount phones/<id>/data:/data)
                 -> poll getprop sys.boot_completed == 1 -> disable animation scales (Balanced/UltraLowRam)
                 -> configure proxy (direct or LocalProxyBridge via host.docker.internal)
          4. Persist Status = Running & LastStartedAtUtc in SQLite
          5. InstallPendingBootstrapAppsAsync:
               - Skip entries already present in InstalledBootstrapApps
               - RedroidDocker: PhoneAppPackageManager (local -> version cache -> shared store -> HTTP + PK magic check)
                 -> docker cp + pm install -r (or split APK pm install-create/write/commit)
               - Record success; catch & translate errors (never abort phone session) -> raise BootstrapProgressChanged

Stop:
  PhoneManagerService.StopAsync(phoneId)
    --> ScrcpyLauncher.CloseAsync(phoneId) (kill scrcpy + adb disconnect)
    --> provider.StopAsync(phoneId) (docker stop -t 5 && rm -f, keeps /data intact; disposes proxy bridge & releases port)
    --> Persist Status = Stopped
```

### 2.3 Cloud Sync Flow (`CloudSyncService`)

```text
PushProfileAsync(profileId, forceUnlock):
  1. Abort if the profile is currently running
  2. Acquire lease lock: locks/<profileId>.lock.json (TTL/owner check + read-after-write verify)
  3. Start background renewal loop (interval = LeaseDuration / 3, min 5s)
  4. ProfileArchiveService.ArchiveProfileAsync -> .tar.gz excluding Cache/Code Cache/GPUCache/GrShaderCache/
     DawnCache/ShaderCache/Crashpad/Service Worker/CacheStorage/Singleton* + embedded .managerprofile-manifest.json
  5. Upload profiles/<profileId>.tar.gz and profiles/<profileId>.meta.json via ICloudStorageProvider
  6. Stop renewal loop, release lock (only if LockToken matches), clean .tmp/

PullProfileAsync(profileId, forceUnlock):
  1..3 same as Push (operation = "pull")
  4. Read .meta.json and verify BrowserEngineType matches local profile
  5. Download .tar.gz, verify ArchiveSha256, and extract into user-data-dir
  6. Release lock & clean .tmp/
```

---

## 3. Extending via Adapters (Plugin Pattern)

### 3.1 Adding a New `IPhoneProvider` (e.g., Physical ADB Box, iOS Box, Cloud API)

1. **Define provider metadata:** Reuse an existing `PhoneProviderType` (`LocalAdbBox`, `LocalIosBox`, `CloudApi`, `CustomHttp` already have fixed GUIDs in `BuiltInPhoneProviders`), or add a new enum value, update `PhoneProviderCapabilities.ForProviderType(...)`, and add a SQLite migration `V008...`.
2. **Implement `IPhoneProvider`** under `src/ManagerProfile.Infrastructure/Phones/`:
   - Implement every contract member in `src/ManagerProfile.Core/Interfaces/IPhoneInterfaces.cs`: `TestConnectionAsync`, `StartAsync`, `StopAsync`, `RebootAsync`, `GetTelemetryAsync`, `ListAppsAsync`, `InstallAppAsync`, `UninstallAppAsync`, `SendInputAsync`, `CaptureScreenAsync`, and `GetEventLogAsync`.
   - Route external CLI calls through `IExternalCommandRunner` (`ArgumentList`, injection-safe, binary stdout support).
3. **Register in DI:**
   - Replace/add the implementation in `phoneProviders` inside `src/ManagerProfile.Desktop/Services/AppServices.cs`.
   - Mirror the registration in `phoneProviderAdapters` inside `src/ManagerProfile.Node/Program.cs` so headless VPS hosts expose it too.
4. **Update UI readiness badge (if applicable):** Adjust `PhoneProviderItemViewModel.IsReady` so the modal displays `"Sẵn sàng"` instead of `"Giai đoạn 2"`.
5. **Add offline unit/integration tests** in `tests/ManagerProfile.Infra.Tests/` using fake `IExternalCommandRunner` or mock `HttpMessageHandler`.

### 3.2 Adding a New `ICloudStorageProvider`

1. Add a value to `CloudStorageProviderKind` in `src/ManagerProfile.Core/Models/CloudSyncModels.cs` along with its `AppSettings` keys and validation logic in `CloudSyncSettings.Validate`.
2. Implement `ICloudStorageProvider` (`src/ManagerProfile.Core/Interfaces/ICloudStorageProvider.cs`).
3. Register the new provider branch in `CloudStorageProviderFactory.Create(CloudSyncSettings)` (`src/ManagerProfile.Infrastructure/CloudSync/CloudStorageProviderFactory.cs`).
4. Wire loading/saving in `CloudSyncService`, plus UI fields in `SettingsViewModel` and `SettingsView.axaml`.

### 3.3 Overriding Download Catalogs Without Recompiling

- **Browser dependency catalog:** store a JSON array of `BrowserDependencyEntry` under `AppSettings` key `dependencies.catalog_override_json`, or override a single engine/runtime via `dependencies.<engine>.<rid>.url` (plus `.sha256`, `.version`, `.format`, `.kind`, `.executable`).
- **Cloud Phone bootstrap app catalog:** store a JSON array of `PhoneAppCatalogItem` under `AppSettings` key `phones.app_catalog_override`.

---

## 4. Development & Testing Standards

### 4.1 Docker-Only Build & Test (No Host `.NET SDK`)

The `dotnet` container (`docker-compose.yml` / `docker/Dockerfile.dotnet`) runs as non-root UID/GID `1000:1000` with a persistent `nuget-cache` volume so `bin/` and `obj/` stay owned by your host user:

```bash
# Release build (0 warnings, 0 errors required)
docker compose run --rm dotnet dotnet build ManagerProfile.sln -c Release -warnaserror

# Full unit & integration suite (headless — no X11 needed)
docker compose run --rm dotnet dotnet test ManagerProfile.sln -c Release --no-build

# Run a single test project
docker compose run --rm dotnet dotnet test tests/ManagerProfile.Core.Tests -c Release --no-build
docker compose run --rm dotnet dotnet test tests/ManagerProfile.Infra.Tests -c Release --no-build
docker compose run --rm dotnet dotnet test tests/ManagerProfile.Desktop.Tests -c Release --no-build
```

> **100% offline tests:** Test suites rely on mock HTTP servers, temp SQLite files, and fake command runners rather than external networks or a live Docker daemon.

### 4.2 Avalonia UI Conventions (Enforced by Automated Guards)

1. **0% Web / WebView:** native Skia rendering via Avalonia v11+ only.
2. **Compiled bindings enabled:** `ManagerProfile.Desktop.csproj` sets `<AvaloniaUseCompiledBindingsByDefault>true</AvaloniaUseCompiledBindingsByDefault>` — declare `x:DataType` on every View and `DataTemplate`.
3. **`ZERO_HARDCODED_COLORS`:** never hardcode hex values on `Background`, `Foreground`, `BorderBrush`, `Fill`, or `Stroke` in `App.axaml` or `Views/*.axaml` *(only `BoxShadow` is permitted)*. Always reference `{DynamicResource ...}` keys defined in `src/ManagerProfile.Desktop/Styles/ThemeResources.axaml` so **Light** and **Dark** themes remain consistent. Enforced by `Task50UiAlignmentValidationTests`.
4. **`AppIcon` / `AppIconCatalog` (ban `<PathIcon>`):** Avalonia's `PathIcon` fills geometries instead of stroking them, turning line icons into solid blobs. Use `<controls:AppIcon Data="{x:Static vm:AppIconCatalog.<Name>}" />`. Enforced by `Task49IconStrokeTests.NoView_UsesPathIconForCatalogGeometry`.
5. **Input alignment & horizontal `NumericUpDown`:** every `NumericUpDown` must define `Minimum`, `Maximum`, `ClipValueToMinMax="True"`, and `AllowSpin="True"`. Global styles in `App.axaml` enforce `MinHeight="36"`, `VerticalContentAlignment="Center"`, and the horizontal `[ value | − | + ]` spinner layout. Enforced by `Task50UiAlignmentValidationTests`.
6. **OS interop isolation:** keep all P/Invoke calls (Win32, POSIX, Linux `/proc`) inside `ManagerProfile.Platform` guarded by `OperatingSystem.IsWindows()`, `OperatingSystem.IsMacOS()`, and `OperatingSystem.IsLinux()`.
