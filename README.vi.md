# ManagerProfile

[English](README.md) | **Tiếng Việt**

🌐 **Trang giới thiệu & Tài liệu (English / Tiếng Việt):** [https://vynhatduy.github.io/manager-profile/](https://vynhatduy.github.io/manager-profile/)

📖 **Wiki:** [github.com/vynhatduy/manager-profile/wiki](https://github.com/vynhatduy/manager-profile/wiki) · ⬇️ **Tải xuống:** [Bản mới nhất](https://github.com/vynhatduy/manager-profile/releases/latest) · 💬 **Thảo luận:** [github.com/vynhatduy/manager-profile/discussions](https://github.com/vynhatduy/manager-profile/discussions)

[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4)](https://dotnet.microsoft.com/)
[![Avalonia UI](https://img.shields.io/badge/Avalonia%20UI-11.3.11-8B44AC)](https://avaloniaui.net/)
[![SQLite](https://img.shields.io/badge/SQLite-Microsoft.Data.Sqlite%208.0-003B57)](https://learn.microsoft.com/dotnet/standard/data/sqlite/)
[![Docker](https://img.shields.io/badge/Build-Docker%20Only-2496ED)](docker-compose.yml)
[![License](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](LICENSE)
[![CI](https://github.com/vynhatduy/manager-profile/actions/workflows/ci.yml/badge.svg)](https://github.com/vynhatduy/manager-profile/actions/workflows/ci.yml)

Ứng dụng **quản lý hồ sơ trình duyệt Antidetect Browser & thiết bị Box Cloud Phone (Android / iOS) Desktop Native đa nền tảng**, chạy cục bộ (**local-first**), xây dựng bằng **C# / .NET 8**, **Avalonia UI v11+**, **SQLite** và **ASP.NET Core Kestrel Minimal API** nhúng — **0% Web / WebView** (render GPU bằng Skia, mục tiêu `< 80 MB RAM` khi nhàn rỗi).

![Giao diện ManagerProfile](assets/dashboard.png)

---

## Tài liệu Hệ thống (`docs/vi/`)

| Tài liệu | Nội dung chính |
| :--- | :--- |
| [docs/vi/API_REFERENCE.md](docs/vi/API_REFERENCE.md) | Tài liệu kết nối & tích hợp Local REST API (`/api/v1/health`, `/api/v1/profiles/*`, `/api/v1/phones/*`), enum hợp lệ, mã lỗi HTTP và code mẫu Python/Node.js (Playwright, Puppeteer, ADB/Appium). |
| [docs/vi/USER_GUIDE.md](docs/vi/USER_GUIDE.md) | Hướng dẫn cài đặt Linux/Windows, First-Run Setup, sử dụng Antidetect Browser, tối ưu RAM, Proxy/Cookie/Extension, Cloud Sync, Automation & Box Cloud Phone. |
| [docs/vi/MAINTENANCE_AND_OPS.md](docs/vi/MAINTENANCE_AND_OPS.md) | Sơ đồ lưu trữ thực tế, lịch sử migration SQLite `V001`–`V011`, sao lưu/khôi phục, khóa `AppSettings`, vận hành Redroid Docker/ARM/zRAM/KSM và bảng xử lý sự cố. |
| [docs/vi/ARCHITECTURE_AND_DEV.md](docs/vi/ARCHITECTURE_AND_DEV.md) | Kiến trúc Modular Monolith 9 project, các luồng lõi, hướng dẫn mở rộng `IPhoneProvider`/`ICloudStorageProvider`, quy trình build/test Docker và chuẩn giao diện Avalonia. |
| [docs/vi/RELEASE_GUIDE.md](docs/vi/RELEASE_GUIDE.md) | Quy trình tăng phiên bản, đóng gói Linux/Windows qua Docker & script riêng lẻ, phát hành tự động GitHub Actions (`v*`) và kiểm chứng `SHA256SUMS.txt`. |
| [docs/CHANGELOG.md](docs/CHANGELOG.md) | Lịch sử thay đổi, tính năng mới và bản sửa lỗi theo chuẩn Keep a Changelog. |

*(Bản tài liệu Tiếng Anh: xem [README.md](README.md) và [`docs/en/`](docs/en/API_REFERENCE.md).)*

---

## Kiến trúc Solution (9 project)

| Project | Vai trò |
| :--- | :--- |
| `src/ManagerProfile.Core` | Entities, enums, validation, bộ sinh Fingerprint & Mobile Device Spec (`LuhnHelper`, `MobileDevicePresets`), Cron parser, Window layout calculator, quy tắc loại trừ archive, interfaces (thuần .NET 8 BCL) |
| `src/ManagerProfile.Platform` | OS interop bọc qua `OperatingSystem.IsWindows()/IsMacOS()/IsLinux()` (Browser discovery, Win32 Job Object / POSIX Process Group, Linux `Pss:` memory reader, Window Tiling, Win32 LL Input Hook) |
| `src/ManagerProfile.Infrastructure` | SQLite (`V001`–`V011`), repositories, `CoreManager`, `BrowserDependencyService`, `ProfileStorageService`, `LocalProxyBridge`, `ChromiumLauncher` + CDP, `CloudSyncService` (S3/R2 SigV4 + SFTP), `PhoneManagerService`, `SimulatedPhoneProvider`, `RedroidDockerPhoneProvider`, `ScrcpyLauncher`, `AutomationSchedulerService`, `RemoteNodeClient` |
| `src/ManagerProfile.Api` | Kestrel Minimal API (`LocalApiServer`, mặc định `127.0.0.1:19995`, bắt buộc `X-API-Key` khi bind non-loopback; 24 routes cho Browser & Cloud Phone) |
| `src/ManagerProfile.Node` | Host daemon headless nhẹ cho VPS Linux (**không phụ thuộc Avalonia/X11**, mặc định `--headless=new`) |
| `src/ManagerProfile.Desktop` | Giao diện Avalonia UI v11+ (`Hồ sơ`, `Cloud Phone`, `Kho Proxy`, `Extensions`, `Automation & Nodes`, `Cài đặt`, mặc định Sáng / hỗ trợ Tối) |
| `tests/ManagerProfile.Core.Tests` | Unit tests cho Domain, Fingerprint, Mobile presets, Proxy helpers, Window Layout/Sync, Cloud rules, Cron parser, Phone app catalog |
| `tests/ManagerProfile.Infra.Tests` | Integration tests SQLite `V001`–`V011`, `CoreManager`, `LocalProxyBridge`, `ChromiumLauncher` + mock CDP, Process Manager, REST API Browser & Phone, Redroid provider, Scrcpy launcher, Cloud Sync S3 SigV4, Scheduler, Remote Node |
| `tests/ManagerProfile.Desktop.Tests` | Kiểm thử ViewModel & guard AXAML headless (`ZERO_HARDCODED_COLORS`, `AppIcon`, căn chỉnh input, Cloud Phone UI — không cần X11 trong Docker) |

---

## Tính năng chính

### Antidetect Browser
- **5 trình duyệt & Tải lõi lười:** `PortableChromium` (`ungoogled-chromium` / `fingerprint-chromium` `148.0.7778.215`), Chrome, Edge, Brave, Cốc Cốc; xác minh SHA-256, chống Zip-Slip/Tar-Slip/symlink thoát root; tự tải ở lần bấm `Mở` đầu tiên.
- **Lưu trữ cô lập & Fingerprint xác định:** cấu trúc `<profiles_root>/<profile_id>/<engine_type>/`, chặn trỏ vào thư mục cấu hình trình duyệt hệ thống, Import/Export Cookie (JSON/Netscape) & Bookmark, bộ sinh Fingerprint SHA-256 + `SplitMix64` nhất quán.
- **Tối ưu RAM & Chủ động xả RAM:** 3 chế độ `Standard`, `Balanced` (mặc định, tự xả `90s`), `UltraLowRam` (tự xả `45s`) qua CDP `Memory.forciblyPurgeJavaScriptMemory` (+ Win32 `EmptyWorkingSet`), nút `Giải phóng RAM ngay`, đo RAM Linux chính xác bằng `Pss:` (`smaps_rollup`).
- **Local Proxy Bridge & GeoIP:** socket thuần .NET 8 hỗ trợ HTTP/HTTPS/SOCKS5 (`ATYP = 0x03` chống rò DNS + RFC 1929), xác thực ngầm không popup.
- **Window Tools & Automation:** Sắp xếp cửa sổ (Auto Grid / N×M / Cascade), Window Synchronizer (hook native đầy đủ trên Windows), Cron Scheduler 5 trường (`MANAGER_PROFILE_API_URL`, `MANAGER_PROFILE_IDS`, `MANAGER_PROFILE_GROUP_ID`) + `ManagerProfile.Node` VPS Linux.
- **Cloud Sync tự chủ:** nén `.tar.gz` loại bỏ cache/lock (giảm ≥ 70%), S3/Cloudflare R2/MinIO (SigV4 thuần BCL), SFTP (`SSH.NET 2026.0.0`), khóa phân tán lease TTL & Force Unlock.

### Box Cloud Phone
- **2 Backend sẵn sàng + 4 slot mở rộng:** `Simulated` (Android & iOS, không cần Docker, sinh PNG thuần C# `PurePngRenderer`) và `RedroidDocker` (Android container thật trên Linux có kernel `binder` và tự bật GPU `/dev/dri`), kèm 4 slot Giai đoạn 2 (`LocalAdbBox`, `LocalIosBox`, `CloudApi`, `CustomHttp`).
- **Scrcpy 60 FPS & Cửa sổ màn hình ảo:** Tự ưu tiên `scrcpy` (tương thích `1.25` cờ `-b` và `2.x`) cùng `VirtualPhoneScreenWindow` (Tap/Swipe/nhập chữ/nút cứng, chụp PNG, Telemetry, cài APK thật, Nhật ký).
- **Chế độ RAM & 11 Bootstrap Apps:** `Standard`, `Balanced` (`720×1280`, `--memory=1536m`), `UltraLowRam` (`540×960`, `low_ram=true`, `--memory=1152m`). Danh mục mặc định gồm 11 ứng dụng (5 tải trực tiếp: Cromite x86_64, F-Droid, Aurora Store, APKPure, Telegram; 6 cục bộ/kho chung: Chrome, Facebook, TikTok, Instagram, Shopee, Zalo), hỗ trợ split APK `.apk`/`.xapk`/`.apkm` và banner thử cài lại.

---

## Build & Test trong Docker (Không cài `.NET SDK` trên host)

```bash
git clone https://github.com/vynhatduy/manager-profile.git
cd manager-profile
docker compose build dotnet
docker compose run --rm dotnet dotnet build ManagerProfile.sln -c Release -warnaserror
docker compose run --rm dotnet dotnet test ManagerProfile.sln -c Release --no-build
```

Kết quả kiểm chứng mới nhất (`Release`, **`0 Warning(s), 0 Error(s)`**):
- `ManagerProfile.Core.Tests`: **230 / 230 Passed**
- `ManagerProfile.Desktop.Tests`: **94 / 94 Passed**
- `ManagerProfile.Infra.Tests`: **201 / 201 Passed**
- **Tổng cộng: 525 / 525 Passed (100%)**

---

## Local REST API (`http://127.0.0.1:19995`)

Mọi JSON dùng `snake_case`; enum trả chuỗi `PascalCase` theo C#. Khi bật `api_key` (bắt buộc nếu bind non-loopback), truyền header `X-API-Key: <secret>`. Xem đầy đủ 24 route và ví dụ Python/Node.js tại [docs/vi/API_REFERENCE.md](docs/vi/API_REFERENCE.md).

| Nhóm | Endpoint |
| :--- | :--- |
| Health | `GET /api/v1/health` |
| Antidetect Browser | `GET/POST /api/v1/profiles`, `GET/PUT/DELETE /api/v1/profiles/{id}`, `POST .../start`, `POST .../stop`, `GET .../status` |
| Box Cloud Phone | `GET /api/v1/phones/providers`, `GET /api/v1/phones/app-catalog`, `GET/POST /api/v1/phones`, `GET/PUT/DELETE /api/v1/phones/{id}`, `POST .../start`, `POST .../stop`, `POST .../reboot`, `GET .../status`, `GET .../apps`, `POST .../apps/install`, `POST .../input`, `GET .../screenshot` (`image/png`) |

---

## Chạy Remote Linux Headless Node (`ManagerProfile.Node`)

```bash
./ManagerProfile.Node \
  --host 0.0.0.0 \
  --port 19995 \
  --api-key "mat-khau-api-manh" \
  --allow-non-loopback \
  --headless
```

Biến môi trường tương ứng: `MP_HOST`, `MP_PORT`, `MP_API_KEY`, `MP_ALLOW_NON_LOOPBACK=true`, `MP_DB_PATH`, `MP_PROFILES_DIR`, `MP_CORES_DIR`, `MP_HEADLESS=true`. Thêm VPS tại mục **Automation & Nodes → Remote Node** trên app Desktop.

---

## Đóng gói Native đa nền tảng (`v1.1.1`)

```bash
# Đóng gói 1 lệnh trong Docker (Linux + Windows Portable + SHA256SUMS.txt)
docker compose run --rm dotnet ./scripts/package-all.sh 1.1.1
```

- **Linux (`linux-x64`):** `./scripts/package-linux.sh 1.1.1 linux-x64`
- **Windows (`win-x64`):** `.\scripts\package-windows.ps1 -Version "1.1.1" -Runtime "win-x64"` *(bản native ReadyToRun + bộ cài Inno Setup `.exe` được build trên GitHub Actions `windows-latest`)*
- **macOS (`osx-arm64` / `osx-x64`):** `./scripts/package-macos.sh 1.1.1 osx-arm64`
- **CI/CD:** đẩy tag `v*` hoặc chạy thủ công `workflow_dispatch` trên [`.github/workflows/release.yml`](.github/workflows/release.yml). Xem chi tiết tại [docs/vi/RELEASE_GUIDE.md](docs/vi/RELEASE_GUIDE.md).

---

## Lược đồ SQLite (`V001`–`V011`)

Các migration trong `src/ManagerProfile.Infrastructure/Data/Migrations/`:
- `V001InitialSchema` (`Groups`, `Tags`, `Proxies`, `BrowserCores`, `Extensions`, `Profiles`, `ProfileTags`, `AppSettings`, `SchemaMigrations`)
- `V002AddResourceLimits` (`Profiles.ResourceLimitJson`)
- `V003AddAutomationScheduler` (`ScheduledJobs`, `JobExecutionLogs`)
- `V004AddStartupUrls` (`Profiles.StartupUrlsJson`)
- `V005AddCloudPhones` (`PhoneProviders`, `PhoneProfiles`, `PhoneProfileTags` + 5 provider mặc định)
- `V006AddRedroidProvider` (seed `Android Docker (Redroid)`)
- `V007AddPhoneRamModeAndBootstrapApps` (`PhoneProfiles.RamMode`, `BootstrapAppsJson`, `InstalledBootstrapAppsJson`)
- `V008AddProxyRotateUrl` (`Proxies.RotateIpUrl`, `Proxies.LastRotatedAtUtc`)
- `V009AddProfileSoftDelete` (`Profiles.DeletedAtUtc` + index, cấu hình thời gian giữ thùng rác)
- `V010AddVpnProfilesAndNetworkMode` (bảng `VpnProfiles`, `Profiles.NetworkMode`, `Profiles.VpnProfileId`)
- `V011AddVpnProviders` (bảng `VpnProviders`, `VpnProfiles.ProviderId`/`ExternalId` + partial unique index)

---

## Lưu ý Bảo mật & Giấy phép

- [English README](README.md) · [Quy tắc kỹ thuật (`AGENTS.md`)](AGENTS.md) · [Đặc tả tổng thể (`docs/project_spec_master_prompt.md`)](docs/project_spec_master_prompt.md)
- SQL tham số hóa toàn bộ; bảo vệ Path Traversal / Zip-Slip / Tar-Slip / symlink; `X-API-Key` so sánh constant-time trên non-loopback bind; `SSH.NET 2026.0.0`.
- Kế hoạch tăng cường bảo mật: mật khẩu Proxy, secret Cloud Sync và API key Remote Node hiện lưu cục bộ trong bảng `AppSettings` (SQLite); dự kiến tích hợp OS keychain.
- Phát hành theo giấy phép **Apache License 2.0** — xem [LICENSE](LICENSE).

## Chính sách ký số (Code Signing Policy)

- File phát hành chỉ được build bởi GitHub Actions từ mã nguồn gắn tag trong repo công khai này; bản build cục bộ không bao giờ được phát hành chính thức.
- Chỉ các file Windows (bộ cài và bản portable) mới được gửi ký số. Hồ sơ xin ký số miễn phí cho mã nguồn mở của [SignPath Foundation](https://signpath.org) đã nộp ngày 2026-12-29; trong lúc chờ duyệt, bản tải Windows chưa có chữ ký và có thể hiện cảnh báo "unknown publisher" — luôn đối chiếu file tải với `SHA256SUMS.txt` trên [trang releases](https://github.com/vynhatduy/manager-profile/releases).
- Vai trò: tác giả, người rà soát và người phê duyệt yêu cầu ký số đều là maintainer duy nhất, Vy Nhật Duy ([@vynhatduy](https://github.com/vynhatduy)).
- Nghi ngờ file bị giả mạo hoặc lạm dụng chữ ký: báo cáo riêng tư qua [GitHub Security Advisories](https://github.com/vynhatduy/manager-profile/security/advisories/new) (xem [SECURITY.md](SECURITY.md)).
