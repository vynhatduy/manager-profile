# Tài liệu Vận hành, Bảo trì & Xử lý Sự cố (`ManagerProfile`)

Tài liệu dành cho kỹ sư vận hành/DevOps và người dùng nâng cao, đối chiếu trực tiếp từ `src/ManagerProfile.Infrastructure/`, `src/ManagerProfile.Platform/`, `src/ManagerProfile.Desktop/Services/CrashLogger.cs` và `scripts/build-redroid-arm.sh`.

> **Ngôn ngữ:** [English](../en/MAINTENANCE_AND_OPS.md) | **Tiếng Việt**
>
> **Liên kết nhanh:** [README.vi.md](../../README.vi.md) · [Tham chiếu REST API](API_REFERENCE.md) · [Hướng dẫn Sử dụng](USER_GUIDE.md) · [Kiến trúc & Phát triển](ARCHITECTURE_AND_DEV.md)

---

## 1. Sơ đồ Lưu trữ, Migration SQLite & Sao lưu

### 1.1 Đường dẫn gốc theo hệ điều hành

`LocalApplicationData` được phân giải bởi `Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)` (fallback `AppContext.BaseDirectory`):

| Môi trường | Đường dẫn dữ liệu ứng dụng (`<app_data>`) |
| :--- | :--- |
| Linux | `~/.local/share/ManagerProfile/` *(hoặc `$XDG_DATA_HOME/ManagerProfile/`)* |
| Windows | `%LOCALAPPDATA%\ManagerProfile\` |
| macOS | `~/Library/Application Support/ManagerProfile/` |
| Chạy trong Docker (`docker-compose.yml`) | `/workspace/.runtime-data/ManagerProfile/` (`XDG_DATA_HOME=/workspace/.runtime-data`) |

### 1.2 Cây thư mục thực tế trên đĩa

```text
<app_data>/
├── manager_profile.db              # Cơ sở dữ liệu SQLite chính (chế độ WAL)
├── manager_profile.db-wal          # Write-Ahead Log (tồn tại khi app đang chạy / chưa checkpoint)
├── manager_profile.db-shm          # Shared-memory index cho WAL
├── crash.log                       # Log lỗi toàn cục từ CrashLogger (append-only)
├── .secret.key                     # Khóa AES-256-GCM cục bộ trên Linux/macOS (chmod 600, Windows dùng DPAPI)
├── cores/                          # Gói trình duyệt portable (CoreManagerOptions)
│   ├── <engine>-<version>/         # Ví dụ: portablechromium-148.0.7778.215/, coccoc-156.0.8078.102-1/
│   ├── .downloads/                 # Cache file nén tạm (<engine>-<version>.<ext>.part -> .<ext>)
│   └── .tmp/                       # Thư mục giải nén / backup tạm (tự dọn sau commit)
└── downloads/
    └── browsers/                   # Bộ cài trình duyệt hệ thống (Windows .exe / macOS .dmg)

<profiles_root>/                    # Chọn ở First-Run Setup (mặc định: <app_data>/profiles/)
├── <profile_id>/
│   └── <engine_type>/              # Cô lập tuyệt đối từng profile & engine (chrome/edge/brave/coccoc/portablechromium)
│       ├── Default/                # Dữ liệu Chromium (Bookmarks, Cookies SQLite, Local Storage...)
│       └── ManagerProfile/
│           └── cookies.json        # Bản cookie import/export nội bộ của ProfileStorageService
├── .tmp/                           # Thư mục staging tạm khi clone hoặc Cloud Sync push/pull
├── phones/
│   └── <phone_id>/
│       ├── state.json              # Trạng thái giả lập (SimulatedPhoneProvider)
│       └── data/                   # Bind-mount vào /data của container RedroidDocker
└── downloads/
    └── apks/
        └── <packageId>/
            ├── <versionName>/
            │   └── app.apk         # Cache tải trực tiếp (atomic .part -> app.apk)
            └── *.apk|*.xapk|*.apkm # Kho APK chung — tự quét & tái sử dụng cho mọi máy tạo sau
```

### 1.3 Lịch sử SQLite Migrations hiện tại (`V001`–`V011`)

Mọi migration nằm trong `src/ManagerProfile.Infrastructure/Data/Migrations/` và được chạy tự động qua `DatabaseMigrator.InitializeAsync()` bên trong transaction, ghi nhận vào bảng `SchemaMigrations`:

| Version | Tên class | `Name` trong `SchemaMigrations` | Thay đổi chính |
| :--- | :--- | :--- | :--- |
| `1` | `V001InitialSchema` | `InitialSchema` | Tạo các bảng `Groups`, `Tags`, `Proxies`, `BrowserCores`, `Extensions`, `Profiles`, `ProfileTags`, `AppSettings`, các index cơ bản và seed `api.port='19995'`, `ui.theme='Light'`, `app.schema_version='1'`. |
| `2` | `V002AddResourceLimits` | `AddResourceLimits` | Thêm cột `ResourceLimitJson TEXT NOT NULL DEFAULT '{}'` vào bảng `Profiles`. |
| `3` | `V003AddAutomationScheduler` | `AddAutomationScheduler` | Tạo bảng `ScheduledJobs`, `JobExecutionLogs` và index `IX_JobExecutionLogs_JobId_StartedAt`. |
| `4` | `V004AddStartupUrls` | `AddStartupUrls` | Thêm cột `StartupUrlsJson TEXT NOT NULL DEFAULT '[]'` vào `Profiles` và backfill an toàn từ cột cũ `StartupUrl`. |
| `5` | `V005AddCloudPhones` | `AddCloudPhones` | Tạo bảng `PhoneProviders`, `PhoneProfiles`, `PhoneProfileTags` cùng các index; seed 5 provider mặc định (Simulated bật sẵn, 4 provider Giai đoạn 2 tắt). |
| `6` | `V006AddRedroidProvider` | `AddRedroidProvider` | Seed idempotent provider `Android Docker (Redroid)` (`IsBuiltIn = 1`, `IsEnabled = 1`, `SupportedOs = 'Android'`, `CredentialsJson = RedroidProviderSettings.ToJson()`). |
| `7` | `V007AddPhoneRamModeAndBootstrapApps` | `AddPhoneRamModeAndBootstrapApps` | Thêm 3 cột vào `PhoneProfiles`: `RamMode INTEGER NOT NULL DEFAULT 1`, `BootstrapAppsJson TEXT NOT NULL DEFAULT '[]'`, `InstalledBootstrapAppsJson TEXT NOT NULL DEFAULT '[]'`. |
| `8` | `V008AddProxyRotateUrl` | `AddProxyRotateUrl` | Thêm 2 cột vào `Proxies`: `RotateIpUrl TEXT NULL` và `LastRotatedAtUtc TEXT NULL`. |
| `9` | `V009AddProfileSoftDelete` | `AddProfileSoftDelete` | Thêm cột `DeletedAtUtc TEXT NULL` và index `IX_Profiles_DeletedAtUtc` vào bảng `Profiles`; seed `trash.retention_days='30'`. |
| `10` | `V010AddVpnProfilesAndNetworkMode` | `AddVpnProfilesAndNetworkMode` | Tạo bảng `VpnProfiles` (+ indexes); thêm `NetworkMode INTEGER NOT NULL DEFAULT 0` và `VpnProfileId TEXT NULL` vào `Profiles`; tự động backfill `NetworkMode = 1 WHERE ProxyId IS NOT NULL`. |
| `11` | `V011AddVpnProviders` | `AddVpnProviders` | Tạo bảng `VpnProviders`; thêm `ProviderId TEXT NULL` và `ExternalId TEXT NULL` vào `VpnProfiles` cùng partial unique index `UX_VpnProfiles_Provider_ExternalId` để chống trùng lặp khi đồng bộ lại. |

*(Schema version hiện tại: **`11`**.)*

### 1.4 Quy trình Sao lưu & Khôi phục an toàn (trước khi nâng cấp)

1. **Dừng toàn bộ phiên:** Đóng hết trình duyệt đang mở, dừng các container Redroid và thoát `ManagerProfile.Desktop` / `ManagerProfile.Node` để SQLite flush WAL sạch sẽ.
2. **Sao lưu SQLite an toàn:**
   - Cách chuẩn (khuyến nghị):
     ```bash
     mkdir -p ~/backup-mp-$(date +%F)
     sqlite3 ~/.local/share/ManagerProfile/manager_profile.db ".backup ~/backup-mp-$(date +%F)/manager_profile.db"
     ```
   - Hoặc copy đồng bộ **cả 3 tệp** (nếu tồn tại): `manager_profile.db`, `manager_profile.db-wal`, `manager_profile.db-shm`.
3. **Sao lưu thư mục hồ sơ & kho APK (bỏ qua cache nặng):**
   ```bash
   tar --exclude='*/Cache' --exclude='*/Code Cache' --exclude='*/GPUCache' \
       --exclude='*/GrShaderCache' --exclude='*/DawnCache' --exclude='*/ShaderCache' \
       --exclude='*/Crashpad' --exclude='*/Service Worker/CacheStorage' \
       --exclude='SingletonLock' --exclude='SingletonSocket' --exclude='SingletonCookie' \
       -czf ~/backup-mp-$(date +%F)/profiles_root.tar.gz -C "<parent_of_profiles_root>" "<profiles_root_folder>"
   ```
4. **Khôi phục:** Dừng ứng dụng, xóa các file `-wal`/`-shm` cũ, chép lại `manager_profile.db` và giải nén `profiles_root.tar.gz` về đúng đường dẫn cũ, kiểm tra quyền sở hữu thuộc user hiện tại (`chmod`/`chown`).

### 1.5 Danh sách khóa `AppSettings` quan trọng

Tổng hợp toàn bộ khóa thực tế trong mã nguồn:

| Khóa `AppSettings` | Giá trị mặc định / Kiểu | Nơi đọc/ghi & Ý nghĩa |
| :--- | :--- | :--- |
| `app.schema_version` | `'11'` | Phiên bản schema SQLite hiện hành (do migrations cập nhật). |
| `vpn.singbox_binary_path` | *(tùy chọn)* | Đường dẫn binary `sing-box` tùy chỉnh (ưu tiên cao nhất trước `<cores_dir>/vpn/sing-box/` và `$PATH`). |
| `vpn.singbox_download_url` | *(tùy chọn)* | Ghi đè URL tải gói `sing-box` (`v1.11.15`). |
| `vpn.singbox_sha256` | *(tùy chọn)* | Mã SHA-256 kiểm tra khi tải `sing-box`. |
| `vpn.warp_api_url` | `https://api.cloudflareclient.com/v0a2158/reg` | Ghi đè endpoint đăng ký thiết bị Cloudflare WARP (`VpnSafetySettings.WarpApiUrlSettingKey`). |
| `vpn.mullvad_wg_api_url` | `https://api.mullvad.net/wg/` | Ghi đè endpoint đăng ký khóa WireGuard Mullvad (`VpnSafetySettings.MullvadWgApiUrlSettingKey`). |
| `vpn.mullvad_relays_url` | `https://api.mullvad.net/public/relays/wireguard/v1/` | Ghi đè endpoint lấy danh sách relay Mullvad (`VpnSafetySettings.MullvadRelaysUrlSettingKey`). |
| `trash.retention_days` | `'30'` | Số ngày giữ profile trong Thùng rác trước khi tự động dọn vĩnh viễn khi khởi động app (`0` = tắt tự động dọn). |
| `update.auto_check_enabled` | `'true'` | Bật/tắt tự động kiểm tra bản phát hành mới khi khởi động (`UpdateSettings.AutoCheckEnabledSettingKey`; đọc fallback khóa cũ `updates.auto_check_enabled`). |
| `update.feed_url` | `https://api.github.com/repos/vynhatduy/manager-profile/releases/latest` | URL GitHub Releases API (hoặc mirror tương thích) để kiểm tra cập nhật (`UpdateSettings.FeedUrlSettingKey`; đọc fallback `updates.github_repo`). |
| `update.skipped_version` | *(trống)* | Phiên bản người dùng đã chọn bỏ qua (`UpdateSettings.SkippedVersionSettingKey`). |
| `update.last_checked_utc` | *(trống)* | Dấu thời gian UTC (ISO-8601) của lần kiểm tra cập nhật gần nhất (`UpdateSettings.LastCheckedUtcSettingKey`). |
| `update.include_prerelease` | `'false'` | Bật/tắt nhận bản thử nghiệm (`beta`/`rc`) từ endpoint `/releases` (`UpdateSettings.IncludePrereleaseSettingKey`). |
| `updates.auto_check_enabled` | *(legacy fallback)* | Khóa cũ Wave 3 chỉ được đọc dự phòng khi `update.auto_check_enabled` chưa được lưu. |
| `updates.github_repo` | *(legacy fallback)* | Khóa cũ Wave 3 chỉ được đọc dự phòng khi `update.feed_url` chưa được lưu. |
| `api.port` | `'19995'` | Cổng Local REST API (`LocalApiOptions.PortSettingKey`). |
| `api.require_auth` | `'false'` | Bật/tắt yêu cầu header `X-API-Key` trên Local REST API (`LocalApiOptions.RequireAuthSettingKey`). |
| `api.key` | *(trống, mã hóa `enc:v1:`)* | Khóa xác thực `X-API-Key` (`LocalApiOptions.ApiKeySettingKey`), tự động mã hóa cục bộ. |
| `proxy.kill_switch_enabled` | `'true'` | Bật/tắt Proxy Kill-Switch fail-closed (`ProxySafetySettings.KillSwitchEnabledSettingKey`). |
| `ui.theme` | `'Light'` | Giao diện `'Light'` hoặc `'Dark'`. |
| `app.profiles_root_configured` | `'true'` | Cờ xác nhận đã hoàn tất `First-Run Setup`. |
| `storage.profiles_root` | *(người dùng chọn)* | Khóa chính lưu đường dẫn gốc `profiles_root` (`IProfileStoragePathProvider`). |
| `storage.profiles_dir` | *(legacy fallback)* | Khóa cũ được `FirstRunSetupViewModel` ghi song song và `SettingsViewModel` sử dụng. |
| `storage.cores_dir` | *(đường dẫn cores)* | Thư mục lưu lõi trình duyệt portable (`CoreManagerOptions.CoresDirSettingKey`). `AppServices` và `SettingsViewModel` đọc/áp dụng trực tiếp; `ManagerProfile.Node` ưu tiên `--cores-dir`/`MP_CORES_DIR`, nếu không đặt sẽ đọc `storage.cores_dir`. |
| `browser.path.<engine>` | *(tùy chọn)* | Đường dẫn thủ công cho trình duyệt hệ thống (`chrome`, `edge`, `brave`, `coccoc`) qua `BrowserDetector`. |
| `dependencies.catalog_override_json` | *(JSON array)* | Ghi đè toàn bộ danh mục gói trình duyệt (`IBrowserDependencyCatalog`). |
| `dependencies.<engine>.<rid>.url` | *(URL)* | Ghi đè riêng URL tải cho từng cặp engine/runtime (ví dụ `dependencies.coccoc.linux-x64.url`). Kèm các khóa phụ: `.sha256`, `.version`, `.format`, `.kind`, `.executable`. |
| `phones.app_catalog_override` | *(JSON array)* | Ghi đè danh mục Bootstrap Apps (`IPhoneAppCatalogService`). |
| `remote_nodes.list` | *(JSON array)* | Danh sách VPS `RemoteNode` (tên, URL, `ApiKey`). |
| `cloud.enabled` | `'false'` | Bật/tắt Cloud Sync. |
| `cloud.provider` | `'S3Compatible'` | `'S3Compatible'` hoặc `'Sftp'`. |
| `cloud.machine_id` | *(tự sinh `<host>-<6hex>`)* | Định danh máy dùng cho khóa phiên phân tán. |
| `cloud.lock_lease_seconds` | `'300'` | Thời gian giữ khóa phiên (`30–86400` giây). |
| `cloud.encryption.enabled` | `'false'` | Bật/tắt mã hóa đầu-cuối (E2E AES-256-GCM + PBKDF2-SHA256) cho gói archive Cloud Sync. |
| `cloud.encryption.passphrase` | *(trống, mã hóa `enc:v1:`)* | Passphrase dẫn xuất khóa E2E cho gói archive Cloud Sync. |
| `cloud.s3.endpoint`, `cloud.s3.region`, `cloud.s3.bucket`, `cloud.s3.key_prefix`, `cloud.s3.access_key_id`, `cloud.s3.secret_access_key`, `cloud.s3.session_token`, `cloud.s3.use_path_style` | `region='auto'`, `use_path_style='true'` | Cấu hình S3 / Cloudflare R2 / MinIO (AWS SigV4 thuần BCL). `secret_access_key` tự mã hóa `enc:v1:`. |
| `cloud.sftp.host`, `cloud.sftp.port`, `cloud.sftp.username`, `cloud.sftp.password`, `cloud.sftp.private_key_path`, `cloud.sftp.private_key_passphrase`, `cloud.sftp.base_path` | `port='22'`, `base_path='/manager-profile'` | Cấu hình SFTP / VPS (`SSH.NET`). `password` và `private_key_passphrase` tự mã hóa `enc:v1:`. |
| `brave.disable_shields.<profileId>` | `'true'` | Tùy chọn tắt Brave Shields & Rewards theo từng hồ sơ. |
| `cloud.profile_optin.<profileId>` | `'false'` | Cờ ghi nhớ ưu tiên đồng bộ Cloud trên UI. |

> **Bảo mật lưu trữ cục bộ (`ISecretProtector`):** Toàn bộ trường nhạy cảm (`api.key`, `cloud.s3.secret_access_key`, `cloud.sftp.password`, `cloud.sftp.private_key_passphrase`, `cloud.encryption.passphrase`, `RemoteNode.ApiKey`, `ProxyServer.Password`, `VpnProfile.RawConfigOrUri`, `VpnProvider.SubscriptionUrl`, và `VpnProvider.ApiKeyOrToken`) được tự động mã hóa với tiền tố `enc:v1:`: dùng **Windows DPAPI** (`CurrentUser`) trên Windows và **AES-256-GCM** kèm file khóa `.secret.key` (`chmod 600`) trên Linux/macOS. File JSON cấu hình tạm của `sing-box` cũng được đặt `chmod 600` (POSIX) tại `<app_data>/vpn-runtime/` và xóa ngay khi dừng tunnel. Dữ liệu plaintext cũ vẫn đọc tương thích ngược và tự mã hóa lại ở lần ghi kế tiếp. Khi sao lưu máy Linux/macOS, hãy giữ an toàn cả `.secret.key` cùng với `manager_profile.db`.

---

## 2. Bảo trì Môi trường Linux & Redroid Docker

### 2.1 Kiểm tra điều kiện chạy trên Linux host

```bash
# 1. Kiểm tra kernel module binder (RedroidDockerPhoneProvider kiểm tra /dev/binderfs, /dev/binder và /proc/filesystems)
grep -i binder /proc/filesystems
ls -la /dev/binder /dev/binderfs 2>/dev/null || echo "Chưa mount /dev/binderfs (thử modprobe)"
# Nếu thiếu binder:
sudo modprobe binder_linux devices="binder,hwbinder,vndbinder"

# 2. Kiểm tra Docker daemon & quyền user
docker info --format '{{.ServerVersion}}'
groups | grep -q docker || echo "Thêm user vào nhóm docker: sudo usermod -aG docker $USER (rồi đăng nhập lại)"

# 3. Kiểm tra GPU DRM (để tự bật chế độ host GPU khi GpuMode=auto)
ls -la /dev/dri 2>/dev/null || echo "Không có /dev/dri -> sẽ fallback sang guest (phần mềm)"

# 4. Kiểm tra adb & scrcpy (đạt 60 FPS)
adb version && scrcpy --version
# Cài nhanh trên Ubuntu / Linux Mint:
sudo apt install -y adb scrcpy
```

### 2.2 Dựng image Redroid hỗ trợ app ARM (`scripts/build-redroid-arm.sh`)

Image mặc định `redroid/redroid:12.0.0_64only-latest` chỉ hỗ trợ `x86_64`. Để chạy các ứng dụng ARM (`Facebook`, `TikTok`, `Instagram`, `Shopee`, `Zalo`) trên host `x86_64`:

```bash
# Cần sẵn docker, git, python3, python3-pip
chmod +x scripts/build-redroid-arm.sh
./scripts/build-redroid-arm.sh 12.0.0    # hoặc 11.0.0
```

Script sẽ clone `https://github.com/ayasa520/redroid-script.git` về `~/.cache/manager-profile/redroid-script`, cài `requirements.txt` và chạy `python3 redroid.py -a <version> -n` để tích hợp `libndk_translation`.

Sau khi build xong:
1. Kiểm tra tag: `docker images | grep redroid`.
2. Mở **`ManagerProfile` → `Cloud Phone` → `Nhà cung cấp (Providers)`** và đổi **`ImageName`** của `Android Docker (Redroid)` sang `redroid/redroid:12.0.0-ndk-latest` (hoặc đúng tag bạn vừa dựng) rồi nhấn **`Lưu`**.

### 2.3 Dọn container `mp-redroid-*` mồ côi

Tên container do `RedroidDockerPhoneProvider.GetContainerName(phoneId)` sinh theo định dạng `mp-redroid-<8_hex_đầu>` (19 ký tự). Nếu app bị tắt cưỡng bức (`SIGKILL`), có thể kiểm tra và dọn container mồ côi:

```bash
# Liệt kê toàn bộ container Redroid do ManagerProfile tạo
docker ps -a --filter "name=mp-redroid-" --format "table {{.ID}}\t{{.Names}}\t{{.Status}}\t{{.Ports}}"

# Dừng và xóa một container cụ thể (KHÔNG làm mất dữ liệu /data nằm trên host)
docker stop -t 5 mp-redroid-xxxxxxxx && docker rm -f mp-redroid-xxxxxxxx

# Dọn sạch toàn bộ container mp-redroid-* đã tắt
docker ps -a -q --filter "name=mp-redroid-" --filter "status=exited" | xargs -r docker rm
```

### 2.4 Tối ưu RAM host Linux (zRAM & KSM)

Khi chạy nhiều profile Chromium hoặc nhiều container Redroid cùng lúc:
- **Chọn chế độ RAM phù hợp trong app:** dùng `Cân bằng` hoặc `Siêu tiết kiệm` cho cả Browser lẫn Cloud Phone (`Balanced`: giới hạn container `--memory=1536m`, `UltraLowRam`: `--memory=1152m` + `ro.config.low_ram=true`).
- **Bật zRAM trên Linux (Ubuntu / Linux Mint):**
  ```bash
  sudo apt install -y zram-tools
  sudo systemctl enable --now zramswap
  swapon --show
  ```
- **Tùy chọn bật KSM (Kernel Samepage Merging)** để gộp các trang bộ nhớ trùng nhau giữa nhiều container Android:
  ```bash
  echo 1 | sudo tee /sys/kernel/mm/ksm/run
  echo 100 | sudo tee /sys/kernel/mm/ksm/pages_to_scan
  ```

### 2.5 Lưu ý vận hành trên Windows

- **`RedroidDocker` trên Windows:** Redroid yêu cầu Linux kernel module `binder`, do đó Docker Desktop trên Windows với kernel WSL2 mặc định thường **không** có sẵn `binder_linux` (phải tự biên dịch kernel WSL2 hoặc bật tính năng tương ứng).
- **Khuyến nghị thực tế:** Trên Windows, hãy dùng **`Simulated`** để phát triển/kiểm thử cục bộ; với vận hành Android Docker Redroid hoặc trình duyệt headless số lượng lớn, triển khai **`ManagerProfile.Node`** trên máy chủ/VPS Linux có sẵn `binder` và kết nối từ giao diện Windows qua mục **`Automation & Nodes` → `Remote Node`** hoặc REST API.

---

## 3. Cẩm nang Xử lý Sự cố (Troubleshooting)

| Triệu chứng | Nguyên nhân gốc rễ | Cách xử lý |
| :--- | :--- | :--- |
| Cài APK báo `INSTALL_FAILED_NO_MATCHING_ABIS` | App chỉ chứa thư viện `arm64-v8a` / `armeabi-v7a`, trong khi container Redroid đang chạy `x86_64` thuần thiếu `libndk_translation`. | Chạy `./scripts/build-redroid-arm.sh 12.0.0`, đổi `ImageName` trong modal **Providers** sang bản `-ndk-latest`, hoặc chọn file `.apk` hỗ trợ `x86_64`. |
| Cài app lần đầu báo `INSTALL_PARSE_FAILED_NOT_APK` hoặc lỗi HTTP `403`/HTML | Nguồn tải trả về trang HTML/Cloudflare hoặc file hỏng `< 50 KB` (`PhoneAppPackageManager` tự từ chối và xóa `.part`). | Chọn file `.apk`/`.xapk`/`.apkm` cục bộ bằng nút **`Chọn .apk`**, hoặc chép sẵn vào `<profiles_root>/downloads/apks/<packageId>/`, hoặc cài qua `Aurora Store` / `F-Droid`. |
| Cài APK báo `INSTALL_FAILED_MISSING_SPLIT` | Dùng file APK đơn tách từ bộ split bundle mà thiếu phần split. | Tải và chọn file **`.xapk`** hoặc **`.apkm`** đầy đủ (provider tự cài qua `pm install-create` / `install-write` / `install-commit`). |
| Trình duyệt không mở lên, báo thoát sớm trước khi mở cổng CDP | Thiếu thư viện runtime Chromium, lỗi setuid sandbox trên bản portable Linux, hoặc biến môi trường container. | Đọc chi tiết `stderr` trên modal lỗi (có nút **`Sao chép lỗi`**). Bản portable Linux tự gắn `--no-sandbox` và `--disable-setuid-sandbox` nếu thiếu SUID `chrome-sandbox`. Nếu chạy trong Docker, đặt `MP_DISABLE_CHROMIUM_SANDBOX=1` và `MP_DISABLE_DEV_SHM_USAGE=1` (hoặc rebuild image). |
| Lỗi `Refusing to launch profile using shared system browser config directory` hoặc khóa `SingletonLock` | `user-data-dir` trỏ vào cấu hình Chrome hệ thống (`~/.config/google-chrome`, ...) hoặc tiến trình Chromium cũ còn giữ file lock `SingletonLock`/`SingletonSocket`/`SingletonCookie`. | Giữ nguyên thư mục `<profiles_root>/<id>/<engine>/` do app cấp. Nếu crash đột ngột để lại tiến trình mồ côi: kiểm tra `ps aux \| grep ManagerProfile-`, kill sạch tiến trình cũ rồi xóa riêng file `SingletonLock` / `SingletonSocket` / `SingletonCookie` trong thư mục profile bị kẹt. |
| Lỗi Proxy có xác thực (`user:pass`) trên Browser trả `502 Bad Gateway` | `LocalProxyBridge` chủ động đổi `407 Proxy Authentication Required` từ upstream sang `502` (không kèm `Proxy-Authenticate`) để tránh Chromium bật popup mật khẩu. | Kiểm tra lại `Username`/`Password`, loại proxy (`HTTP`/`HTTPS`/`SOCKS5`) và chạy **`Kiểm tra proxy đã chọn`** ở trang **`Kho Proxy`**. |
| Container Redroid không đi được qua proxy có xác thực hoặc `socks5://` | Container không truy cập trực tiếp `127.0.0.1` của máy host. | `RedroidDockerPhoneProvider` đã tự gắn `--add-host=host.docker.internal:host-gateway` và đặt `http_proxy` trỏ `host.docker.internal:<proxy_local_port>`. Hãy kiểm tra firewall (`ufw`/iptables) trên host có chặn lưu lượng từ Docker bridge (`docker0`) vào cổng cục bộ của `LocalProxyBridge` hay không. |
| Cloud Sync báo `Profile is locked by machine '...'` (treo khóa sau khi máy kia mất điện/crash) | Khóa lease `locks/<profileId>.lock.json` trên S3/SFTP chưa hết hạn (`cloud.lock_lease_seconds`, mặc định 300s). | Đợi hết thời gian lease hoặc xác nhận chắc chắn máy kia đã dừng profile, sau đó chọn profile → menu **`Thêm`** → **`Mở khóa Cloud đã chọn`** (`Force Unlock`). |
| Màn hình Cloud Phone đen/giật hoặc app Desktop lỗi GPU / OpenGL | Driver GPU Linux thiếu EGL/Mesa hoặc không có `/dev/dri` khi ép `GpuMode=host`. | Với **Redroid**: đổi `GpuMode` sang `auto` hoặc `guest` (render phần mềm) và bật **`Chế độ độ phân giải nhẹ (720×1280 @ 320dpi)`**. Với **Desktop chạy trong container/X11 phần mềm**: đặt `LIBGL_ALWAYS_SOFTWARE=1`. |
| Cần kiểm tra lỗi khi mở không được hoặc app crash | Ngoại lệ chưa bắt trên UI/background thread. | Đọc tệp **`<app_data>/crash.log`** do `CrashLogger` ghi tự động (mỗi bản ghi gồm timestamp UTC ISO-8601, nguồn `source` và full stack trace). Gửi kèm phần log mới nhất và phiên bản app/OS khi báo lỗi. |
| Báo thiếu kernel module binder trên Linux | Kernel chưa nạp hoặc chưa mount `/dev/binderfs` / `/dev/binder`. | Chạy `sudo modprobe binder_linux devices="binder,hwbinder,vndbinder"` và bấm lại **`Kiểm tra kết nối`** trong modal **Providers**. |
| Bấm `Màn hình` Redroid không mở được `scrcpy` | Chưa cài `adb`/`scrcpy` hoặc phiên bản cũ không tương thích cờ bitrate dài. | Cài `sudo apt install -y adb scrcpy`. `ScrcpyLauncher` đã dùng cờ ngắn `-b` để tương thích cả `scrcpy 1.25` lẫn `2.x`. |
