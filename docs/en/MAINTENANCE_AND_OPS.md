# Maintenance, Operations & Troubleshooting (`ManagerProfile`)

> **Language:** **English** | [Tiếng Việt](../vi/MAINTENANCE_AND_OPS.md)
>
> **Quick Links:** [README.md](../../README.md) · [REST API Reference](API_REFERENCE.md) · [User Guide](USER_GUIDE.md) · [Architecture & Development](ARCHITECTURE_AND_DEV.md)

Operational runbook for DevOps engineers and power users, derived directly from `src/ManagerProfile.Infrastructure/`, `src/ManagerProfile.Platform/`, `src/ManagerProfile.Desktop/Services/CrashLogger.cs`, and `scripts/build-redroid-arm.sh`.

---

## 1. Storage Layout, SQLite Migrations & Backup

### 1.1 Base App Data Paths by OS

`LocalApplicationData` is resolved via `Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)` (falling back to `AppContext.BaseDirectory`):

| Environment | Application Data Directory (`<app_data>`) |
| :--- | :--- |
| Linux | `~/.local/share/ManagerProfile/` *(or `$XDG_DATA_HOME/ManagerProfile/`)* |
| Windows | `%LOCALAPPDATA%\ManagerProfile\` |
| macOS | `~/Library/Application Support/ManagerProfile/` |
| Docker Compose (`docker-compose.yml`) | `/workspace/.runtime-data/ManagerProfile/` (`XDG_DATA_HOME=/workspace/.runtime-data`) |

### 1.2 Actual Directory Tree on Disk

```text
<app_data>/
├── manager_profile.db              # Primary SQLite database (WAL mode)
├── manager_profile.db-wal          # Write-Ahead Log (present while open / uncheckpointed)
├── manager_profile.db-shm          # Shared-memory index for WAL
├── crash.log                       # Global append-only crash log from CrashLogger
├── .secret.key                     # Local AES-256-GCM key file on Linux/macOS (chmod 600; Windows uses DPAPI)
├── cores/                          # Managed portable browser cores (CoreManagerOptions)
│   ├── <engine>-<version>/         # e.g. portablechromium-148.0.7778.215/, coccoc-156.0.8078.102-1/
│   ├── .downloads/                 # Atomic download cache (<engine>-<version>.<ext>.part -> .<ext>)
│   └── .tmp/                       # Temporary extraction/backup staging (cleaned on commit)
└── downloads/
    └── browsers/                   # Downloaded system browser installers (Windows .exe / macOS .dmg)

<profiles_root>/                    # Selected during First-Run Setup (default: <app_data>/profiles/)
├── <profile_id>/
│   └── <engine_type>/              # Strictly isolated per profile & engine (chrome/edge/brave/coccoc/portablechromium)
│       ├── Default/                # Chromium user data (Bookmarks, Cookies SQLite, Local Storage...)
│       └── ManagerProfile/
│           └── cookies.json        # Internal cookie snapshot used by ProfileStorageService
├── .tmp/                           # Staging folder for profile cloning and Cloud Sync push/pull
├── phones/
│   └── <phone_id>/
│       ├── state.json              # Persisted state for SimulatedPhoneProvider
│       └── data/                   # Bind-mounted to /data inside RedroidDocker containers
└── downloads/
    └── apks/
        └── <packageId>/
            ├── <versionName>/
            │   └── app.apk         # Direct-download cache (atomic .part -> app.apk)
            └── *.apk|*.xapk|*.apkm # Shared local APK store auto-detected across profiles
```

### 1.3 SQLite Migration History (`V001`–`V011`)

All migrations live under `src/ManagerProfile.Infrastructure/Data/Migrations/` and execute transactionally via `DatabaseMigrator.InitializeAsync()`, recorded in `SchemaMigrations`:

| Version | Class Name | `Name` in `SchemaMigrations` | Summary |
| :--- | :--- | :--- | :--- |
| `1` | `V001InitialSchema` | `InitialSchema` | Creates `Groups`, `Tags`, `Proxies`, `BrowserCores`, `Extensions`, `Profiles`, `ProfileTags`, `AppSettings`, base indexes, and seeds `api.port='19995'`, `ui.theme='Light'`, `app.schema_version='1'`. |
| `2` | `V002AddResourceLimits` | `AddResourceLimits` | Adds `ResourceLimitJson TEXT NOT NULL DEFAULT '{}'` to `Profiles`. |
| `3` | `V003AddAutomationScheduler` | `AddAutomationScheduler` | Creates `ScheduledJobs`, `JobExecutionLogs`, and `IX_JobExecutionLogs_JobId_StartedAt`. |
| `4` | `V004AddStartupUrls` | `AddStartupUrls` | Adds `StartupUrlsJson TEXT NOT NULL DEFAULT '[]'` to `Profiles` and safely backfills from legacy `StartupUrl`. |
| `5` | `V005AddCloudPhones` | `AddCloudPhones` | Creates `PhoneProviders`, `PhoneProfiles`, `PhoneProfileTags` plus indexes; seeds 5 built-in providers (`Simulated` enabled, 4 Phase 2 stubs disabled). |
| `6` | `V006AddRedroidProvider` | `AddRedroidProvider` | Idempotently seeds `Android Docker (Redroid)` (`IsBuiltIn = 1`, `IsEnabled = 1`, `SupportedOs = 'Android'`, `CredentialsJson = RedroidProviderSettings.ToJson()`). |
| `7` | `V007AddPhoneRamModeAndBootstrapApps` | `AddPhoneRamModeAndBootstrapApps` | Adds `RamMode INTEGER NOT NULL DEFAULT 1`, `BootstrapAppsJson TEXT NOT NULL DEFAULT '[]'`, and `InstalledBootstrapAppsJson TEXT NOT NULL DEFAULT '[]'` to `PhoneProfiles`. |
| `8` | `V008AddProxyRotateUrl` | `AddProxyRotateUrl` | Adds `RotateIpUrl TEXT NULL` and `LastRotatedAtUtc TEXT NULL` to `Proxies`. |
| `9` | `V009AddProfileSoftDelete` | `AddProfileSoftDelete` | Adds `DeletedAtUtc TEXT NULL` and index `IX_Profiles_DeletedAtUtc` to `Profiles`; seeds `trash.retention_days='30'`. |
| `10` | `V010AddVpnProfilesAndNetworkMode` | `AddVpnProfilesAndNetworkMode` | Creates `VpnProfiles` table (+ indexes); adds `NetworkMode INTEGER NOT NULL DEFAULT 0` and `VpnProfileId TEXT NULL` to `Profiles`; backfills `NetworkMode = 1 WHERE ProxyId IS NOT NULL`. |
| `11` | `V011AddVpnProviders` | `AddVpnProviders` | Creates `VpnProviders` table; adds `ProviderId TEXT NULL` and `ExternalId TEXT NULL` to `VpnProfiles` plus partial unique index `UX_VpnProfiles_Provider_ExternalId` to prevent duplicates on re-sync. |

*(Current schema version: **`11`**.)*

### 1.4 Safe Backup & Restore Procedure

1. **Stop all active sessions:** Close running browser profiles, stop Redroid containers, and exit `ManagerProfile.Desktop` / `ManagerProfile.Node` so SQLite flushes its WAL cleanly.
2. **Back up SQLite safely:**
   - Recommended online-safe snapshot:
     ```bash
     mkdir -p ~/backup-mp-$(date +%F)
     sqlite3 ~/.local/share/ManagerProfile/manager_profile.db ".backup ~/backup-mp-$(date +%F)/manager_profile.db"
     ```
   - Or copy **all three files together** (when present): `manager_profile.db`, `manager_profile.db-wal`, `manager_profile.db-shm`.
3. **Archive `profiles_root` (excluding regenerable caches & locks):**
   ```bash
   tar --exclude='*/Cache' --exclude='*/Code Cache' --exclude='*/GPUCache' \
       --exclude='*/GrShaderCache' --exclude='*/DawnCache' --exclude='*/ShaderCache' \
       --exclude='*/Crashpad' --exclude='*/Service Worker/CacheStorage' \
       --exclude='SingletonLock' --exclude='SingletonSocket' --exclude='SingletonCookie' \
       -czf ~/backup-mp-$(date +%F)/profiles_root.tar.gz -C "<parent_of_profiles_root>" "<profiles_root_folder>"
   ```
4. **Restore:** Stop the app, remove stale `-wal`/`-shm` files, copy back `manager_profile.db`, extract `profiles_root.tar.gz` to its original path, and verify ownership matches your OS user.

### 1.5 Important `AppSettings` Keys

Complete inventory of keys referenced in the codebase:

| `AppSettings` Key | Default / Type | Purpose & Code Notes |
| :--- | :--- | :--- |
| `app.schema_version` | `'11'` | Current SQLite schema version (updated by migrations). |
| `vpn.singbox_binary_path` | *(optional)* | Custom `sing-box` executable path (checked before `<cores_dir>/vpn/sing-box/` and `$PATH`). |
| `vpn.singbox_download_url` | *(optional)* | Override download URL for the pinned `sing-box` (`v1.11.15`) archive. |
| `vpn.singbox_sha256` | *(optional)* | Optional SHA-256 digest verified when downloading `sing-box`. |
| `vpn.warp_api_url` | `https://api.cloudflareclient.com/v0a2158/reg` | Override Cloudflare WARP device registration endpoint (`VpnSafetySettings.WarpApiUrlSettingKey`). |
| `vpn.mullvad_wg_api_url` | `https://api.mullvad.net/wg/` | Override Mullvad WireGuard key registration endpoint (`VpnSafetySettings.MullvadWgApiUrlSettingKey`). |
| `vpn.mullvad_relays_url` | `https://api.mullvad.net/public/relays/wireguard/v1/` | Override Mullvad WireGuard relay catalog endpoint (`VpnSafetySettings.MullvadRelaysUrlSettingKey`). |
| `trash.retention_days` | `'30'` | Number of days soft-deleted profiles are retained in Trash before automatic startup purge (`0` = disabled). |
| `update.auto_check_enabled` | `'true'` | Enables/disables background update checks on startup (`UpdateSettings.AutoCheckEnabledSettingKey`; falls back to legacy `updates.auto_check_enabled`). |
| `update.feed_url` | `https://api.github.com/repos/vynhatduy/manager-profile/releases/latest` | GitHub Releases API endpoint (or compatible mirror) (`UpdateSettings.FeedUrlSettingKey`; falls back to `updates.github_repo`). |
| `update.skipped_version` | *(empty)* | Version string explicitly skipped by the user (`UpdateSettings.SkippedVersionSettingKey`). |
| `update.last_checked_utc` | *(empty)* | ISO-8601 UTC timestamp of the last update check (`UpdateSettings.LastCheckedUtcSettingKey`). |
| `update.include_prerelease` | `'false'` | Enables/disables pre-release (`beta`/`rc`) updates via `/releases` (`UpdateSettings.IncludePrereleaseSettingKey`). |
| `updates.auto_check_enabled` | *(legacy fallback)* | Wave 3 key read only as fallback when `update.auto_check_enabled` is unset. |
| `updates.github_repo` | *(legacy fallback)* | Wave 3 key read only as fallback when `update.feed_url` is unset. |
| `api.port` | `'19995'` | Local REST API port (`LocalApiOptions.PortSettingKey`). |
| `api.require_auth` | `'false'` | Enforces `X-API-Key` header on Local REST API routes (`LocalApiOptions.RequireAuthSettingKey`). |
| `api.key` | *(empty, `enc:v1:` encrypted)* | Shared secret for `X-API-Key` (`LocalApiOptions.ApiKeySettingKey`), encrypted locally at rest. |
| `proxy.kill_switch_enabled` | `'true'` | Enables/disables fail-closed Proxy Kill-Switch (`ProxySafetySettings.KillSwitchEnabledSettingKey`). |
| `ui.theme` | `'Light'` | `'Light'` or `'Dark'`. |
| `app.profiles_root_configured` | `'true'` | Confirms `First-Run Setup` has been completed. |
| `storage.profiles_root` | *(user-selected)* | Primary `profiles_root` path key (`IProfileStoragePathProvider`). |
| `storage.profiles_dir` | *(legacy fallback)* | Legacy path key written alongside `storage.profiles_root` by `FirstRunSetupViewModel` and used by `SettingsViewModel`. |
| `storage.cores_dir` | *(cores path)* | Managed browser cores directory (`CoreManagerOptions.CoresDirSettingKey`). Wired directly in `AppServices` and `SettingsViewModel`; `ManagerProfile.Node` honors `--cores-dir`/`MP_CORES_DIR`, falling back to `storage.cores_dir`. |
| `browser.path.<engine>` | *(optional path)* | Manual system browser executable override (`chrome`, `edge`, `brave`, `coccoc`) via `BrowserDetector`. |
| `dependencies.catalog_override_json` | *(JSON array)* | Overrides the entire browser dependency catalog (`IBrowserDependencyCatalog`). |
| `dependencies.<engine>.<rid>.url` | *(URL)* | Per-engine/runtime URL override (e.g., `dependencies.coccoc.linux-x64.url`). Companion suffixes: `.sha256`, `.version`, `.format`, `.kind`, `.executable`. |
| `phones.app_catalog_override` | *(JSON array)* | Overrides the Cloud Phone bootstrap app catalog (`IPhoneAppCatalogService`). |
| `remote_nodes.list` | *(JSON array)* | Saved Linux VPS `RemoteNode` entries (name, URL, `ApiKey`). |
| `cloud.enabled` | `'false'` | Enables or disables Cloud Sync. |
| `cloud.provider` | `'S3Compatible'` | `'S3Compatible'` or `'Sftp'`. |
| `cloud.machine_id` | *(auto `<host>-<6hex>`)* | Machine identifier used for distributed lease locking. |
| `cloud.lock_lease_seconds` | `'300'` | Lock lease TTL (`30–86400` seconds). |
| `cloud.encryption.enabled` | `'false'` | Enables client-side E2E archive encryption (AES-256-GCM + PBKDF2-SHA256) for Cloud Sync. |
| `cloud.encryption.passphrase` | *(empty, `enc:v1:` encrypted)* | Passphrase used to derive the Cloud Sync E2E encryption key. |
| `cloud.s3.endpoint`, `cloud.s3.region`, `cloud.s3.bucket`, `cloud.s3.key_prefix`, `cloud.s3.access_key_id`, `cloud.s3.secret_access_key`, `cloud.s3.session_token`, `cloud.s3.use_path_style` | `region='auto'`, `use_path_style='true'` | S3 / Cloudflare R2 / MinIO configuration (pure BCL AWS SigV4). `secret_access_key` is encrypted with `enc:v1:`. |
| `cloud.sftp.host`, `cloud.sftp.port`, `cloud.sftp.username`, `cloud.sftp.password`, `cloud.sftp.private_key_path`, `cloud.sftp.private_key_passphrase`, `cloud.sftp.base_path` | `port='22'`, `base_path='/manager-profile'` | SFTP / VPS configuration (`SSH.NET`). `password` and `private_key_passphrase` are encrypted with `enc:v1:`. |
| `brave.disable_shields.<profileId>` | `'true'` | Per-profile Brave Shields & Rewards toggle. |
| `cloud.profile_optin.<profileId>` | `'false'` | Per-profile Cloud Sync preference flag stored from the editor UI. |

> **Local Secret Encryption (`ISecretProtector`):** Sensitive fields (`api.key`, `cloud.s3.secret_access_key`, `cloud.sftp.password`, `cloud.sftp.private_key_passphrase`, `cloud.encryption.passphrase`, `RemoteNode.ApiKey`, `ProxyServer.Password`, `VpnProfile.RawConfigOrUri`, `VpnProvider.SubscriptionUrl`, and `VpnProvider.ApiKeyOrToken`) are automatically encrypted at rest using prefix `enc:v1:` (**Windows DPAPI** `CurrentUser` on Windows; **AES-256-GCM** with a `chmod 600` `.secret.key` file on Linux/macOS). Temporary `sing-box` JSON configs under `<app_data>/vpn-runtime/` are also written with `chmod 600` (POSIX) and deleted immediately on stop. Legacy plaintext values remain readable and are transparently re-encrypted on the next write. Back up `.secret.key` alongside `manager_profile.db` on Linux/macOS.

---

## 2. Linux & Redroid Docker Operations

### 2.1 Host Prerequisites Check

```bash
# 1. Verify kernel binder support (RedroidDockerPhoneProvider checks /dev/binderfs, /dev/binder, and /proc/filesystems)
grep -i binder /proc/filesystems
ls -la /dev/binder /dev/binderfs 2>/dev/null || echo "binderfs not mounted yet (try modprobe)"
# Load module if missing:
sudo modprobe binder_linux devices="binder,hwbinder,vndbinder"

# 2. Verify Docker daemon & user permissions
docker info --format '{{.ServerVersion}}'
groups | grep -q docker || echo "Add user to docker group: sudo usermod -aG docker $USER (re-login required)"

# 3. Check GPU DRM node (enables host GPU acceleration when GpuMode=auto)
ls -la /dev/dri 2>/dev/null || echo "No /dev/dri present -> falls back to software guest GPU mode"

# 4. Check adb & scrcpy (for 60 FPS screen streaming)
adb version && scrcpy --version
# Install on Ubuntu / Linux Mint:
sudo apt install -y adb scrcpy
```

### 2.2 Building ARM-Capable Redroid Images (`scripts/build-redroid-arm.sh`)

The default `redroid/redroid:12.0.0_64only-latest` image supports `x86_64` binaries only. To run ARM-only apps (`Facebook`, `TikTok`, `Instagram`, `Shopee`, `Zalo`) on an `x86_64` Linux host:

```bash
# Requires docker, git, python3, and python3-pip
chmod +x scripts/build-redroid-arm.sh
./scripts/build-redroid-arm.sh 12.0.0    # or 11.0.0
```

This clones `https://github.com/ayasa520/redroid-script.git` into `~/.cache/manager-profile/redroid-script`, installs `requirements.txt`, and executes `python3 redroid.py -a <version> -n` to bake in `libndk_translation`.

Then:
1. Verify the tag: `docker images | grep redroid`.
2. In **ManagerProfile → Cloud Phone → Providers (`Nhà cung cấp`)**, update **`ImageName`** for `Android Docker (Redroid)` to `redroid/redroid:12.0.0-ndk-latest` (or your built tag) and click **Save (`Lưu`)**.

### 2.3 Cleaning Up Orphaned `mp-redroid-*` Containers

Container names are formatted by `RedroidDockerPhoneProvider.GetContainerName(phoneId)` as `mp-redroid-<first_8_hex_chars>` (19 characters). After a hard crash (`SIGKILL`), inspect and remove stale containers safely:

```bash
# List all Redroid containers created by ManagerProfile
docker ps -a --filter "name=mp-redroid-" --format "table {{.ID}}\t{{.Names}}\t{{.Status}}\t{{.Ports}}"

# Stop and remove one container (preserves host /data volume)
docker stop -t 5 mp-redroid-xxxxxxxx && docker rm -f mp-redroid-xxxxxxxx

# Remove all exited mp-redroid-* containers
docker ps -a -q --filter "name=mp-redroid-" --filter "status=exited" | xargs -r docker rm
```

### 2.4 Linux Host RAM Optimization (zRAM & KSM)

- Use **`Balanced`** (`--memory=1536m`) or **`UltraLowRam`** (`--memory=1152m` + `ro.config.low_ram=true`) for browsers and Redroid containers.
- Enable **zRAM** on Ubuntu / Linux Mint:
  ```bash
  sudo apt install -y zram-tools
  sudo systemctl enable --now zramswap
  swapon --show
  ```
- Optionally enable **KSM (Kernel Samepage Merging)** to deduplicate memory pages across containers:
  ```bash
  echo 1 | sudo tee /sys/kernel/mm/ksm/run
  echo 100 | sudo tee /sys/kernel/mm/ksm/pages_to_scan
  ```

### 2.5 Windows Operational Notes

- **`RedroidDocker` on Windows:** Redroid depends on the Linux `binder` kernel module, which default WSL2/Docker Desktop kernels generally omit (unless you compile a custom WSL2 kernel).
- **Recommended setup:** Use **`Simulated`** on Windows for local development/testing. For production Redroid Android containers or high-density headless browsers, run **`ManagerProfile.Node`** on a Linux VPS with `binder` enabled and control it remotely via **Automation & Nodes → Remote Node** or the REST API.

---

## 3. Troubleshooting Guide

| Symptom | Root Cause | Resolution |
| :--- | :--- | :--- |
| APK install fails with `INSTALL_FAILED_NO_MATCHING_ABIS` | The app ships only `arm64-v8a` / `armeabi-v7a` native libs, while the running Redroid image is `x86_64`-only without `libndk_translation`. | Run `./scripts/build-redroid-arm.sh 12.0.0`, switch `ImageName` in the **Providers** modal to the `-ndk-latest` image, or provide an `x86_64`-compatible `.apk`. |
| First-boot app install fails with `INSTALL_PARSE_FAILED_NOT_APK`, HTTP `403`, or HTML response | Remote host returned an HTML/Cloudflare page or truncated file (`≤ 50 KB`), which `PhoneAppPackageManager` rejects without caching. | Pick a local `.apk`/`.xapk`/`.apkm` via **Pick APK (`Chọn .apk`)**, place it in `<profiles_root>/downloads/apks/<packageId>/`, or install from `Aurora Store` / `F-Droid`. |
| APK install fails with `INSTALL_FAILED_MISSING_SPLIT` | Single extracted base APK is missing split archives. | Supply the full **`.xapk`** or **`.apkm`** bundle (automatically installed via `pm install-create` / `install-write` / `install-commit`). |
| Browser exits early before opening CDP port | Missing Chromium shared library, setuid sandbox issue on Linux portable archive, or container restrictions. | Inspect stderr inside the error modal (click **Copy error / `Sao chép lỗi`**). Portable Linux cores auto-pass `--no-sandbox` and `--disable-setuid-sandbox` when SUID `chrome-sandbox` is absent. In Docker, set `MP_DISABLE_CHROMIUM_SANDBOX=1` and `MP_DISABLE_DEV_SHM_USAGE=1`. |
| `Refusing to launch profile using shared system browser config directory` or stale `SingletonLock` | `user-data-dir` points at the host's personal Chrome folder (e.g., `~/.config/google-chrome`), or an orphaned browser still holds `SingletonLock`/`SingletonSocket`/`SingletonCookie`. | Keep profiles under `<profiles_root>/<id>/<engine>/`. If crashed, check `ps aux \| grep ManagerProfile-`, terminate stale processes, then delete only `SingletonLock` / `SingletonSocket` / `SingletonCookie` inside the affected profile folder. |
| Authenticated Browser proxy returns `502 Bad Gateway` | `LocalProxyBridge` rewrites upstream `407 Proxy Authentication Required` to `502` (stripping `Proxy-Authenticate`) so Chromium never displays a blocking auth prompt. | Verify proxy credentials, protocol (`HTTP`/`HTTPS`/`SOCKS5`), and re-run **Check Selected** in **Proxy Pool (`Kho Proxy`)**. |
| Redroid container cannot reach authenticated or `socks5://` proxy | Containers cannot reach the host's `127.0.0.1` directly. | `RedroidDockerPhoneProvider` adds `--add-host=host.docker.internal:host-gateway` and sets `http_proxy` to `host.docker.internal:<proxy_local_port>`. Check host firewall (`ufw`/iptables) rules allowing Docker bridge (`docker0`) traffic to loopback-bound proxy ports. |
| Cloud Sync reports `Profile is locked by machine '...'` after a crash | Lease file `locks/<profileId>.lock.json` on S3/SFTP has not yet expired (`cloud.lock_lease_seconds`, default `300s`). | Wait for lease expiration, or verify the other machine stopped the profile and click **More (`Thêm`) → Force Unlock (`Mở khóa Cloud đã chọn`)**. |
| Black/laggy Cloud Phone screen or Desktop GPU/OpenGL errors | Missing EGL/Mesa drivers or no `/dev/dri` while `GpuMode=host` is forced. | For **Redroid**: switch `GpuMode` to `auto` or `guest` (software rendering) and enable lightweight resolution (`720×1280 @ 320dpi`). For **Desktop in software X11/Docker**: set `LIBGL_ALWAYS_SOFTWARE=1`. |
| Need diagnostic logs for app startup/runtime crashes | Unhandled exception on UI or background thread. | Collect **`<app_data>/crash.log`** written by `CrashLogger` (ISO-8601 UTC timestamp, source tag, full stack trace) along with app version and OS details. |
| Redroid test reports missing `binder` kernel module on Linux | Kernel has not loaded or mounted `/dev/binderfs` or `/dev/binder`. | Run `sudo modprobe binder_linux devices="binder,hwbinder,vndbinder"` and re-click **Test Connection** in the **Providers** modal. |
| Clicking **Screen (`Màn hình`)** on Redroid does not launch `scrcpy` | `adb` or `scrcpy` is missing or incompatible with long bitrate flags. | Install `sudo apt install -y adb scrcpy`. `ScrcpyLauncher` uses the short `-b` flag for compatibility with both `scrcpy 1.25` and `2.x`. |
