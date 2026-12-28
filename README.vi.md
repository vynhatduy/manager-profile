# ManagerProfile

[English](README.md) | **Tiếng Việt**

[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4)](https://dotnet.microsoft.com/)
[![Avalonia UI](https://img.shields.io/badge/Avalonia%20UI-11.3.11-8B44AC)](https://avaloniaui.net/)
[![SQLite](https://img.shields.io/badge/SQLite-Microsoft.Data.Sqlite%208.0-003B57)](https://learn.microsoft.com/dotnet/standard/data/sqlite/)
[![Docker](https://img.shields.io/badge/Build-Docker%20Only-2496ED)](docker-compose.yml)
[![License](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](LICENSE)

Ứng dụng **quản lý profile trình duyệt antidetect Desktop Native đa nền tảng**, chạy cục bộ (**local-first**), xây dựng bằng **C# / .NET 8**, **Avalonia UI v11+**, **SQLite** và **ASP.NET Core Kestrel Minimal API** nhúng — **0% Web / WebView** (mục tiêu `< 80 MB RAM` khi nhàn rỗi).

---

## Kiến trúc Solution (9 project)

| Project | Vai trò |
| :--- | :--- |
| `src/ManagerProfile.Core` | Entities, enums, validation, Fingerprint generator, Cron parser, Window layout calculator, quy tắc loại trừ archive, interfaces |
| `src/ManagerProfile.Platform` | OS interop bọc qua `OperatingSystem.IsWindows()/IsMacOS()/IsLinux()` (Browser discovery, Win32 Job Object / POSIX Process Group, Window Tiling, Win32 LL Input Hook) |
| `src/ManagerProfile.Infrastructure` | SQLite (`V001`–`V003`), repositories, `CoreManager`, `ProfileStorageService`, `LocalProxyBridge`, `ChromiumLauncher` + CDP, `CloudSyncService` (S3/R2 SigV4 + SFTP), `AutomationSchedulerService`, `RemoteNodeClient` |
| `src/ManagerProfile.Api` | Kestrel Minimal API (`LocalApiServer`, mặc định `127.0.0.1:19995`, bắt buộc `X-API-Key` khi bind non-loopback) |
| `src/ManagerProfile.Node` | Host daemon headless nhẹ cho VPS Linux (**không phụ thuộc Avalonia/X11**, mặc định `--headless=new`) |
| `src/ManagerProfile.Desktop` | Giao diện Avalonia UI v11+ (`Profiles`, `Proxies`, `Extensions`, `Browser Cores`, `Automation`, `Settings`, Dark/Light theme) |
| `tests/ManagerProfile.Core.Tests` | Unit tests cho Domain, Fingerprint, Proxy helpers, Window Layout/Sync, Cloud rules, Cron parser |
| `tests/ManagerProfile.Infra.Tests` | Integration tests SQLite `V001`–`V003`, `CoreManager`, `LocalProxyBridge`, `ChromiumLauncher` + mock CDP, Process Manager, REST API, Cloud Sync S3 SigV4 mock server, Scheduler, Remote Node |
| `tests/ManagerProfile.Desktop.Tests` | Kiểm thử ViewModel headless (không cần X11 trong Docker) |

---

## Tính năng chính (Hoàn tất Giai đoạn 1–4)

- **Đa trình duyệt & Quản lý lõi:** Chrome, Edge, Brave, Cốc Cốc + lõi Portable Chromium (`.zip`/`.tar.gz`/`.tar.xz`, SHA-256, chống Zip-Slip/Tar-Slip).
- **Lưu trữ cô lập & Fingerprint xác định:** `user-data-dir` tách theo engine/profile, clone bỏ qua cache/lock, Import/Export Cookie (JSON/Netscape) & Bookmark, bộ sinh Fingerprint SHA-256 + `SplitMix64` nhất quán.
- **Local Proxy Bridge & GeoIP:** socket thuần .NET 8 hỗ trợ HTTP/HTTPS/SOCKS5 (`ATYP = 0x03` chống rò DNS + RFC 1929), xác thực ngầm không popup.
- **Quản lý tiến trình & Giới hạn tài nguyên:** Win32 Job Object (`KILL_ON_JOB_CLOSE` + `JOB_OBJECT_LIMIT_JOB_MEMORY`), POSIX Process Group (`setsid`/`killpg` + đo RSS), cờ CLI + CDP `Network.setBlockedURLs`.
- **Giao diện Desktop Native:** DataGrid với RAM realtime & cảnh báo `RAM !`, thao tác hàng loạt, Editor Profile/Fingerprint/Resource Limits, Kho Proxy, Extensions, Browser Cores, Window Tiling (Auto Grid / N×M / Cascade), Window Synchronizer (Master/Slave), Settings.
- **Cloud Sync tự chủ:** nén `.tar.gz` bỏ qua `Cache`/`Code Cache`/`GPUCache`/`GrShaderCache`/`DawnCache`/`ShaderCache`/`Crashpad`/`Service Worker/CacheStorage`/`Singleton*` (giảm ≥ 70%), S3/Cloudflare R2/MinIO (SigV4 thuần BCL), SFTP (`SSH.NET 2026.0.0`), khóa phân tán lease TTL & Force Unlock.
- **Automation & Remote Node:** Cron Scheduler 5 trường gọi script/AI Agent (`MANAGER_PROFILE_API_URL`, `MANAGER_PROFILE_IDS`, `MANAGER_PROFILE_GROUP_ID`) + `ManagerProfile.Node` chạy ẩn trên VPS Linux có `X-API-Key`.

---

## Build & Test trong Docker (Không cài `.NET SDK` trên host)

```bash
git clone https://github.com/vynhatduy/manager-profile.git
cd manager-profile
docker compose build dotnet
docker compose run --rm dotnet bash -lc 'dotnet build ManagerProfile.sln -c Release && dotnet test ManagerProfile.sln -c Release --no-build'
```

Kết quả kiểm chứng mới nhất (`Release`, `0 Warning(s), 0 Error(s)`):
- `ManagerProfile.Core.Tests`: **160 / 160 Passed**
- `ManagerProfile.Infra.Tests`: **102 / 102 Passed**
- `ManagerProfile.Desktop.Tests`: **24 / 24 Passed**
- **Tổng cộng: 286 / 286 Passed (100%)**

---

## Local REST API (`http://127.0.0.1:19995`)

Mọi JSON dùng `snake_case`. Khi bật `api_key` (bắt buộc nếu bind non-loopback), truyền header `X-API-Key: <secret>`.

| Endpoint | Mô tả |
| :--- | :--- |
| `GET /api/v1/health` | Trạng thái, version, số session đang chạy, URL lắng nghe |
| `GET /api/v1/profiles` | Danh sách profile (`groupId`, `tag`, `status`, `search`) |
| `GET /api/v1/profiles/{id}` | Chi tiết profile (kèm `resource_limits`) |
| `POST /api/v1/profiles` | Tạo profile mới (tự sinh fingerprint & `user-data-dir`) |
| `PUT /api/v1/profiles/{id}` | Cập nhật profile / proxy / extensions / `resource_limits` |
| `DELETE /api/v1/profiles/{id}?force=true` | Xóa profile (`409` nếu đang chạy trừ khi có `force=true`) |
| `POST /api/v1/profiles/{id}/start` | Mở trình duyệt (hỗ trợ `{ "headless": true }`), trả `pid`, `remote_debugging_port`, `ws_endpoint`, `proxy_local_port` |
| `POST /api/v1/profiles/{id}/stop` | Dừng cây tiến trình, giải phóng proxy bridge & port |
| `GET /api/v1/profiles/{id}/status` | Trạng thái chạy, `ram_bytes`, `over_memory_limit`, `ws_endpoint` |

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

Biến môi trường tương ứng: `MP_HOST`, `MP_PORT`, `MP_API_KEY`, `MP_ALLOW_NON_LOOPBACK=true`, `MP_DB_PATH`, `MP_PROFILES_DIR`, `MP_CORES_DIR`, `MP_HEADLESS=true`. Thêm VPS tại mục **Automation → Remote Nodes** trên app Desktop.

---

## Đóng gói Native đa nền tảng (`v1.0.0`)

### 1. Đóng gói 1 lệnh bằng Docker (Linux + Windows Portable)

Không cần cài `.NET SDK` trên máy host (image `dotnet` đã tích hợp sẵn `zip`):

```bash
# Build lại image lần đầu sau khi cập nhật Dockerfile.dotnet
docker compose build dotnet

# Tự đọc phiên bản từ Directory.Build.props (mặc định 1.0.0)
docker compose run --rm dotnet ./scripts/package-all.sh

# Hoặc chỉ định phiên bản cụ thể
docker compose run --rm dotnet ./scripts/package-all.sh 1.0.0
```

Kết quả xuất tại `dist/release/`:
- `ManagerProfile-v<ver>-linux-x64.tar.gz` (gồm `desktop/`, `node/`, `scripts/build-redroid-arm.sh`, `README.vi.md`, `run-manager-profile.sh`)
- `ManagerProfile-v<ver>-linux-x64.AppImage` (tự tạo khi môi trường Linux có `appimagetool`)
- `ManagerProfile-v<ver>-win-x64-portable.zip` (gồm `desktop/`, `node/`, `README.vi.md`)
- `SHA256SUMS.txt` (mã kiểm tra SHA-256 cho toàn bộ gói phát hành)

> **Lưu ý về ReadyToRun (`PublishReadyToRun=true`):** .NET 8 `crossgen2` trên Linux không hỗ trợ biên dịch ReadyToRun chéo sang `win-x64`, vì vậy `scripts/package-all.sh` tự động dùng `-p:PublishReadyToRun=false` khi cross-compile `win-x64` từ container Linux. Bản `win-x64` (cả `.zip` và bộ cài Inno Setup `.exe`) kèm ReadyToRun đầy đủ được build native trên GitHub Actions `windows-latest`.

### 2. Đóng gói riêng từng nền tảng

- **Linux (`linux-x64` — `AppImage` + `.tar.gz`):**
  ```bash
  ./scripts/package-linux.sh 1.0.0 linux-x64
  ```
- **Windows (`win-x64` — Portable `.zip` + Inno Setup `setup.exe`):**
  ```powershell
  .\scripts\package-windows.ps1 -Version "1.0.0" -Runtime "win-x64"
  ```
  (Thêm `-RequireInstaller` để báo lỗi nếu chưa cài Inno Setup 6 tại `C:\Program Files (x86)\Inno Setup 6\ISCC.exe`.)
- **macOS (`osx-arm64` / `osx-x64` — `.app` + `.dmg`):**
  ```bash
  ./scripts/package-macos.sh 1.0.0 osx-arm64
  ```

### 3. Phát hành tự động qua GitHub Actions (`.github/workflows/release.yml`)

- **Theo tag:** đẩy tag `v*` (ví dụ `git tag v1.0.0 && git push origin v1.0.0`) — pipeline tự chạy `test` (0 warnings, 100% pass) → `package-linux` (`.tar.gz` + `.AppImage`) & `package-windows` (`portable.zip` + `setup.exe`) → `release` (sinh `SHA256SUMS.txt` và tạo GitHub Release).
- **Thủ công:** vào tab **Actions → Release Packaging (Linux & Windows) → Run workflow** (`workflow_dispatch`), có thể nhập `version` (để trống sẽ đọc `Directory.Build.props`) và chọn tạo bản `draft`.

---

## Tài liệu Hệ thống (`docs/`)

| Tài liệu | Nội dung chính |
| :--- | :--- |
| [docs/API_REFERENCE.md](docs/API_REFERENCE.md) | Tài liệu kết nối & tích hợp Local REST API (`/api/v1/health`, `/api/v1/profiles/*`, `/api/v1/phones/*`), enum hợp lệ, mã lỗi HTTP và code mẫu Python/Node.js (Playwright, Puppeteer, ADB/Appium). |
| [docs/USER_GUIDE.vi.md](docs/USER_GUIDE.vi.md) | Hướng dẫn cài đặt Linux/Windows, First-Run Setup, sử dụng Antidetect Browser, tối ưu RAM, Proxy/Cookie/Extension, Cloud Sync, Automation & Box Cloud Phone. |
| [docs/MAINTENANCE_AND_OPS.md](docs/MAINTENANCE_AND_OPS.md) | Sơ đồ lưu trữ thực tế, lịch sử migration SQLite `V001`–`V007`, sao lưu/khôi phục, khóa `AppSettings`, vận hành Redroid Docker/ARM/zRAM/KSM và bảng xử lý sự cố. |
| [docs/ARCHITECTURE_AND_DEV.md](docs/ARCHITECTURE_AND_DEV.md) | Kiến trúc Modular Monolith 9 project, các luồng lõi, hướng dẫn mở rộng `IPhoneProvider`/`ICloudStorageProvider`, quy trình build/test Docker và chuẩn giao diện Avalonia. |
| [docs/RELEASE_GUIDE.md](docs/RELEASE_GUIDE.md) | Quy trình tăng phiên bản, đóng gói Linux/Windows qua Docker & script riêng lẻ, phát hành tự động GitHub Actions (`v*`) và kiểm chứng `SHA256SUMS.txt`. |
| [docs/CHANGELOG.md](docs/CHANGELOG.md) | Lịch sử thay đổi, tính năng mới và bản sửa lỗi theo chuẩn Keep a Changelog. |

---

## Tài liệu & Giấy phép

- [English README](README.md)
- [Quy tắc kỹ thuật (`AGENTS.md`)](AGENTS.md)
- [Đặc tả tổng thể (`docs/project_spec_master_prompt.md`)](docs/project_spec_master_prompt.md)
- Phát hành theo giấy phép **Apache License 2.0** — xem [LICENSE](LICENSE).
