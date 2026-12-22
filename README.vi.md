# ManagerProfile

[English](README.md) | **Tiếng Việt**

[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4)](https://dotnet.microsoft.com/)
[![Avalonia UI](https://img.shields.io/badge/Avalonia%20UI-11.3.11-8B44AC)](https://avaloniaui.net/)
[![SQLite](https://img.shields.io/badge/SQLite-Microsoft.Data.Sqlite%208.0-003B57)](https://learn.microsoft.com/dotnet/standard/data/sqlite/)
[![Docker](https://img.shields.io/badge/Build-Docker%20Only-2496ED)](docker-compose.yml)
[![License](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](LICENSE)

Ứng dụng **quản lý profile trình duyệt antidetect Desktop Native đa nền tảng**, chạy cục bộ (**local-first**), được xây dựng bằng **C# / .NET 8**, **Avalonia UI v11+**, **SQLite** và **ASP.NET Core Kestrel Minimal API** nhúng.

Mục tiêu là thay thế GPM Login với toàn quyền kiểm soát dữ liệu, **0% Web / WebView** cho giao diện quản lý (mục tiêu `< 80 MB RAM` khi nhàn rỗi) để nhường tối đa tài nguyên cho các cửa sổ trình duyệt.

---

## Mục lục

- [Mục tiêu cốt lõi](#mục-tiêu-cốt-lõi)
- [Trạng thái hiện tại](#trạng-thái-hiện-tại)
- [Công nghệ sử dụng](#công-nghệ-sử-dụng)
- [Kiến trúc hệ thống](#kiến-trúc-hệ-thống)
- [Cấu trúc thư mục](#cấu-trúc-thư-mục)
- [Tính năng đã hoàn thiện](#tính-năng-đã-hoàn-thiện)
- [Schema cơ sở dữ liệu SQLite](#schema-cơ-sở-dữ-liệu-sqlite)
- [Bắt đầu nhanh (Docker)](#bắt-đầu-nhanh-docker)
- [Chạy kiểm thử tự động](#chạy-kiểm-thử-tự-động)
- [Tùy chọn: Chạy giao diện Native GUI](#tùy-chọn-chạy-giao-diện-native-gui)
- [Lộ trình phát triển](#lộ-trình-phát-triển)
- [Quy tắc kỹ thuật & Quy trình Git](#quy-tắc-kỹ-thuật--quy-trình-git)
- [Ghi chú bảo mật](#ghi-chú-bảo-mật)
- [Tài liệu & Giấy phép](#tài-liệu--giấy-phép)

---

## Mục tiêu cốt lõi

- **Tự chủ dữ liệu (Local-First):** Không phụ thuộc server bên thứ ba. Toàn bộ profile, metadata và cấu hình được lưu cục bộ trong SQLite cùng thư mục cô lập theo từng profile; hỗ trợ đồng bộ cloud tự chủ ở Giai đoạn 4.
- **Native thực thụ (0% Web/WebView):** Không dùng Electron, Tauri, Wails hay trình duyệt nhúng để vẽ UI. Giao diện render GPU/Skia native bằng Avalonia UI v11+ (mục tiêu `< 80 MB RAM`).
- **Hỗ trợ đa trình duyệt (5 nhóm Chromium):**
  1. **Google Chrome** (trình duyệt hệ thống)
  2. **Microsoft Edge** (trình duyệt hệ thống)
  3. **Brave Browser** (trình duyệt hệ thống)
  4. **Cốc Cốc** (trình duyệt hệ thống)
  5. **Lõi Chromium nhẹ dựng sẵn** (`fingerprint-chromium` / Ungoogled Chromium quản lý trong `cores/`)
- **Sẵn sàng Automation & Vận hành quy mô lớn:** Hướng tới Local Proxy Bridge (xác thực HTTP/HTTPS/SOCKS5 ngầm), Local REST API (CDP cho Playwright/Puppeteer/Python), quản lý tiến trình đa nền tảng, sắp xếp cửa sổ, đồng bộ thao tác Master/Slave, giới hạn tài nguyên, Cloud Sync và Remote Linux Headless Node.

---

## Trạng thái hiện tại

| Nhánh / Task | Trạng thái | Ghi chú |
| :--- | :--- | :--- |
| `chore/repo-setup` | Đã merge (`main`) | `.gitignore`, `.dockerignore`, Docker `.NET 8 SDK`, `AGENTS.md`, `docs/CHANGELOG.md` |
| **Task 1.1** `feat/native-avalonia-shell` | Đã merge (`main`) | Solution 7 project, schema SQLite 8 bảng + migration nguyên tử + 7 repositories, khung Avalonia, 41 tests |
| **Task 1.2** `feat/browser-discovery-core` | Đã merge (`main`) | `IBrowserDetector` đa nền tảng, `ICoreManager` (`.zip` / `.tar.gz` / `.tar.xz`, SHA-256), 93 tests pass trên `main` |
| **Task 1.3** `feat/profile-storage-fingerprint` | Đã push (chờ duyệt PR) | `IProfileStorageService` cô lập, Cookie/Bookmark/Extension I/O, `IFingerprintGenerator` xác định |
| **Giai đoạn 2–4** | Kế hoạch | Proxy Bridge, Chromium Launcher, Process Manager, Local REST API, UI đầy đủ, Extensions & Đóng gói |

---

## Công nghệ sử dụng

| Tầng | Công nghệ | Phiên bản / Ghi chú |
| :--- | :--- | :--- |
| Ngôn ngữ & Runtime | C# / .NET 8 (thân thiện Native AOT / self-contained) | SDK `8.0.428` (trong Docker) |
| Giao diện Desktop | Avalonia UI + `Avalonia.Themes.Fluent` + `Avalonia.Fonts.Inter` + `Avalonia.Controls.DataGrid` | `11.3.11` |
| MVVM | `CommunityToolkit.Mvvm` | `8.4.2` |
| Cơ sở dữ liệu | SQLite qua `Microsoft.Data.Sqlite` (migration SQL nguyên tử) | `8.0.*` |
| Giải nén gói Core | BCL (`ZipFile`, `GZipStream`, `TarReader`) + `SharpCompress` (chỉ dùng `.xz` thuần managed) | `0.50.12` |
| Local API (Task 2.4) | ASP.NET Core Minimal API (Kestrel, `Microsoft.AspNetCore.App`) | Tích hợp sẵn .NET 8 |
| Kiểm thử | xUnit + `Microsoft.NET.Test.Sdk` | `2.9.3` / `17.12.0` |
| Công cụ phát triển | Docker + Docker Compose (`mcr.microsoft.com/dotnet/sdk:8.0`, non-root `1000:1000`) | Không cài `.NET SDK` trên host |

---

## Kiến trúc hệ thống

`ManagerProfile` áp dụng kiến trúc **Modular Monolith**, tách biệt rõ tầng nghiệp vụ, tầng giao tiếp hệ điều hành, hạ tầng, API và giao diện.

```mermaid
flowchart TD
    subgraph Host["Máy Host (Không cài .NET SDK)"]
        Docker["Docker Engine & Compose"]
        X11["Màn hình X11 tùy chọn"]
    end

    subgraph Container["Docker Container (mcr.microsoft.com/dotnet/sdk:8.0, UID 1000:1000)"]
        Desktop["ManagerProfile.Desktop (Avalonia UI v11+ / MVVM)"]
        Api["ManagerProfile.Api (Kestrel Local API nhúng)"]
        Infra["ManagerProfile.Infrastructure (SQLite, Browsers, Storage, Proxy, Sync)"]
        Platform["ManagerProfile.Platform (Windows / macOS / Linux Interop)"]
        Core["ManagerProfile.Core (Entities, Enums, Interfaces, Validators)"]
        CoreTests["ManagerProfile.Core.Tests (xUnit)"]
        InfraTests["ManagerProfile.Infra.Tests (xUnit Integration)"]
        Nuget["Named Volume: nuget-cache"]
    end

    Docker --> Container
    Desktop -.->|"GUI profile tùy chọn"| X11
    Desktop --> Core
    Desktop --> Infra
    Desktop --> Platform
    Desktop --> Api
    Api --> Core
    Api --> Infra
    Infra --> Core
    Infra --> Platform
    Platform --> Core
    CoreTests --> Core
    InfraTests --> Infra
    InfraTests --> Core
    Container --> Nuget
```

---

## Cấu trúc thư mục

```text
ManagerProfile.sln
├── docker/
│   └── Dockerfile.dotnet             # Image .NET 8 SDK non-root kèm lib Skia/X11 + sqlite3
├── docker-compose.yml                # Service `dotnet` + service `desktop` (profile `gui`)
├── Directory.Build.props             # Cấu hình chung net8.0, nullable, implicit usings, deterministic
├── AGENTS.md                         # Quy tắc kỹ thuật bắt buộc (Zero-Repeat Bugs, Docker-only, Git)
├── .gitignore                        # Chuẩn cho .NET, Avalonia, IDE, OS, SQLite, cores/, profiles/, secrets
├── .dockerignore                     # Giữ build context Docker gọn nhẹ
├── docs/
│   ├── CHANGELOG.md                  # Nhật ký thay đổi chuẩn Keep a Changelog
│   └── project_spec_master_prompt.md # Đặc tả tổng thể & lộ trình 4 giai đoạn
├── src/
│   ├── ManagerProfile.Core/          # Entities, enums, models, interfaces, validators, parsers
│   ├── ManagerProfile.Platform/      # Lớp trừu tượng OS (đường dẫn browser, probes, đọc version)
│   ├── ManagerProfile.Infrastructure/# SQLite migrations/repositories, BrowserDetector, CoreManager
│   ├── ManagerProfile.Api/           # Cấu hình nền cho Kestrel Local REST API (Task 2.4)
│   └── ManagerProfile.Desktop/       # Giao diện native Avalonia UI v11+ (0% Web/WebView)
└── tests/
    ├── ManagerProfile.Core.Tests/    # Unit test cho validation, defaults, parsers, safety
    └── ManagerProfile.Infra.Tests/   # Integration test (SQLite, migrations, mock HTTP/FS, archives)
```

---

## Tính năng đã hoàn thiện

### 1. Lưu trữ SQLite, Migration nguyên tử & Repositories (`Task 1.1`)
- Tự động bật `PRAGMA foreign_keys = ON`, `PRAGMA busy_timeout = 5000` và chế độ `WAL` cho DB file.
- `DatabaseMigrator` chạy theo version trong transaction nguyên tử, idempotent, chặn trùng version và tự rollback khi lỗi.
- Seed cấu hình mặc định: `api.port = 19995`, `ui.theme = Dark`, `app.schema_version = 1`.
- 7 repository dùng parameterized SQL 100%, kiểm tra dữ liệu đầu vào (`EntityValidator`), escape wildcard `LIKE` khi tìm kiếm, transaction cho `SetTagsAsync` và đảm bảo tối đa 1 core mặc định trên mỗi engine trong `BrowserCores`.

### 2. Tự động nhận diện trình duyệt đa nền tảng (`Task 1.2`)
- `IBrowserDetector` / `BrowserDetector` quét đường dẫn mặc định (kèm `$PATH` trên Linux) trên **Windows**, **macOS** và **Linux** cho:
  - **Google Chrome**
  - **Microsoft Edge**
  - **Brave Browser**
  - **Cốc Cốc** *(trên Linux trả về `IsFound = false` nhẹ nhàng, không ném lỗi khi không cài đặt)*
- Hỗ trợ đường dẫn thực thi thủ công từ người dùng lưu trong `AppSettings` (`browser.path.<engine>`).
- Đọc version binary an toàn theo từng OS:
  - **Windows:** `FileVersionInfo`
  - **macOS:** `.app/Contents/Info.plist` (`CFBundleShortVersionString` / `CFBundleVersion`), fallback `--version`
  - **Linux:** `<binary> --version` có timeout `3s` và kill toàn bộ cây tiến trình khi timeout/cancel
- `SyncSystemBrowsersAsync` đồng bộ vào `BrowserCores` (`IsSystemBrowser = true`), giữ nguyên `Id` / `IsDefault` và không chạm tới các bản ghi `PortableChromium`.

### 3. Quản lý lõi Chromium nhẹ dựng sẵn (`Task 1.2`)
- `ICoreManager` / `CoreManager` quản lý nhiều phiên bản lõi portable tại `<LocalApplicationData>/ManagerProfile/cores` (override qua `CoreManagerOptions`).
- Tải streaming qua `HttpClient` có báo tiến độ `IProgress<CoreDownloadProgress>` (`Downloading` → `VerifyingChecksum` → `Extracting` → `Finalizing` → `Completed`).
- Kiểm tra checksum **SHA-256** streaming (hỗ trợ tiền tố `sha256:`, không phân biệt hoa/thường); sai lệch hoặc lỗi HTTP sẽ hủy ngay và dọn sạch `.tmp/`.
- Giải nén an toàn (`CoreArchiveExtractor`) hỗ trợ **`.zip`**, **`.tar.gz` / `.tgz`** và **`.tar.xz` / `.txz`** (dùng `SharpCompress` `XZStream` thuần C# kết hợp BCL `TarReader`, không cần cài `xz` ngoài):
  - Chống Zip-Slip / Tar-Slip (path traversal)
  - Từ chối symlink / hardlink thoát khỏi thư mục giải nén
  - Khôi phục quyền thực thi POSIX (`UnixFileMode`) và tự unwrap thư mục cha bao ngoài
- Hỗ trợ overwrite backup-swap nguyên tử, đổi default, `ReconcileInstalledCoresAsync` và bảo vệ `UninstallCoreAsync` (từ chối xóa trình duyệt hệ thống hoặc đường dẫn nằm ngoài `cores/`).

### 4. Khung ứng dụng Native Avalonia (`Task 1.1`)
- Cửa sổ Fluent Dark (`ManagerProfile.Desktop`) dùng `CommunityToolkit.Mvvm` và `DataGrid` native (0% Web/WebView).
- Tự khởi tạo/migrate SQLite khi mở ứng dụng và hiển thị thống kê tổng quan DB.

---

## Schema cơ sở dữ liệu SQLite

Migration `V001InitialSchema` tạo đủ 8 bảng nghiệp vụ và bảng `SchemaMigrations`:

| Bảng | Vai trò & Ràng buộc chính |
| :--- | :--- |
| `Groups` | Nhóm profile (`Name` `UNIQUE COLLATE NOCASE`, `SortOrder`) |
| `Tags` | Nhãn/tag (`Name` `UNIQUE COLLATE NOCASE`) |
| `Proxies` | Kho proxy (`ProxyType`, `Host`, `Port CHECK (0..65535)`, auth, GeoIP, latency, `Status`) |
| `BrowserCores` | Trình duyệt hệ thống & lõi Chromium portable (`EngineType`, `Version`, `ExecutablePath`, `ChecksumSha256`, `IsSystemBrowser`, `IsDefault`, `IsInstalled`) |
| `Extensions` | Danh sách extension (`Name`, `Version`, `Path`, `IsEnabledByDefault`) |
| `Profiles` | Cấu hình profile (`GroupId`/`ProxyId`/`BrowserCoreId` FK `ON DELETE SET NULL`, `BrowserEngine`, `UserDataDir`, `FingerprintSeed`, `FingerprintJson`, `ExtensionIdsJson`, `Status`) |
| `ProfileTags` | Bảng nối nhiều-nhiều (`PRIMARY KEY (ProfileId, TagId)`, `ON DELETE CASCADE`) |
| `AppSettings` | Cấu hình key/value (`Key PK`, `Value`, `UpdatedAt`) |
| `SchemaMigrations` | Theo dõi lịch sử migration (`Version PK`, `Name`, `AppliedAt`) |

---

## Bắt đầu nhanh (Docker)

> **Quan trọng:** Bạn **không cần** cài `.NET SDK` trực tiếp trên máy host. Toàn bộ lệnh `dotnet` chạy trong Docker với user non-root (`1000:1000`) và named volume `nuget-cache`.

### Yêu cầu
- Docker Engine (kèm Docker Compose v2)
- Git

### 1. Clone repository
```bash
git clone https://github.com/vynhatduy/manager-profile.git
cd manager-profile
```

### 2. Build image Docker `.NET 8 SDK`
```bash
docker compose build dotnet
```

*(Nếu UID/GID trên máy bạn khác `1000:1000`, truyền `UID=$(id -u) GID=$(id -g)` khi build và chạy).*

### 3. Restore và build (`Release`)
```bash
docker compose run --rm dotnet bash -lc '
  dotnet restore ManagerProfile.sln &&
  dotnet build ManagerProfile.sln -c Release --no-restore
'
```

### 4. Kiểm tra solution & thông tin SDK
```bash
docker compose run --rm dotnet dotnet sln ManagerProfile.sln list
docker compose run --rm dotnet dotnet --info
```

---

## Chạy kiểm thử tự động

Toàn bộ test chạy **offline** trong Docker bằng mock HTTP handler, mock filesystem probe và file nén siêu nhỏ nội bộ (kèm fixture `.tar.xz` 200-byte):

```bash
docker compose run --rm dotnet dotnet test ManagerProfile.sln -c Release --verbosity normal
```

Hoặc chạy lại nhanh không rebuild:

```bash
docker compose run --rm dotnet dotnet test ManagerProfile.sln -c Release --no-build --verbosity normal
```

Trên nhánh `main` hiện tại (`7196805`):
- `ManagerProfile.Core.Tests`: **64 / 64 Passed**
- `ManagerProfile.Infra.Tests`: **29 / 29 Passed**
- Tổng cộng: **93 / 93 Passed** (`0 Warning(s), 0 Error(s)`)

---

## Tùy chọn: Chạy giao diện Native GUI

### Qua Docker X11 Forwarding (máy host Linux)
```bash
docker compose --profile gui run --rm desktop
```

Dữ liệu runtime trong Docker lưu tại `.runtime-data/ManagerProfile/` (đã nằm trong `.gitignore`). Kiểm tra nhanh DB bằng `sqlite3` ngay trong container:

```bash
docker compose run --rm dotnet sqlite3 /workspace/.runtime-data/ManagerProfile/manager_profile.db ".tables" "SELECT * FROM SchemaMigrations;"
```

### Publish Self-Contained (không cần cài `.NET SDK` trên host)
```bash
docker compose run --rm dotnet dotnet publish src/ManagerProfile.Desktop/ManagerProfile.Desktop.csproj \
  -c Release -r linux-x64 --self-contained true -o publish/linux-x64
./publish/linux-x64/ManagerProfile.Desktop
```

---

## Lộ trình phát triển

Xem đặc tả đầy đủ tại [docs/project_spec_master_prompt.md](docs/project_spec_master_prompt.md).

| Giai đoạn | Task | Branch | Phạm vi chính | Trạng thái |
| :--- | :--- | :--- | :--- | :--- |
| Setup | Quản trị & Docker | `chore/repo-setup` | `.gitignore`, `.dockerignore`, Docker `.NET 8`, `AGENTS.md`, `CHANGELOG.md` | Hoàn thành (PR #1) |
| Giai đoạn 1 | Task 1.1 | `feat/native-avalonia-shell` | Khung solution, SQLite 8 bảng, migration, repositories, Avalonia shell | Hoàn thành (PR #2) |
| Giai đoạn 1 | Task 1.2 | `feat/browser-discovery-core` | `IBrowserDetector` đa nền tảng, `ICoreManager` (`.zip`/`.tar.gz`/`.tar.xz`, SHA-256) | Hoàn thành (PR #3) |
| Giai đoạn 1 | Task 1.3 | `feat/profile-storage-fingerprint` | Cô lập `user-data-dir`, clone lọc rác, Cookie/Bookmark/Extension I/O, Fingerprint xác định | Chờ duyệt PR |
| Giai đoạn 2 | Task 2.1 | `feat/local-proxy-bridge` | Local proxy bridge bất đồng bộ (HTTP/HTTPS/SOCKS5 auth) & GeoIP/latency checker | Kế hoạch |
| Giai đoạn 2 | Task 2.2 | `feat/chromium-driver-adapter` | Trình khởi chạy đa trình duyệt (CDP overrides + cờ antidetect core nhẹ) | Kế hoạch |
| Giai đoạn 2 | Task 2.3 | `feat/cross-os-process-manager` | Win32 Job Object / POSIX `setpgid`/`killpg`, theo dõi RAM, dọn tiến trình sạch | Kế hoạch |
| Giai đoạn 2 | Task 2.4 | `feat/local-rest-api` | Kestrel REST API nhúng (`127.0.0.1:19995`), CDP bridge, integration test | Kế hoạch |
| Giai đoạn 3 | Task 3.1 | `feat/ui-avalonia-dashboard` | Sidebar, tìm kiếm/lọc, mở/đóng hàng loạt, `DataGrid` native, Dark/Light theme | Kế hoạch |
| Giai đoạn 3 | Task 3.2 | `feat/ui-profile-proxy-editor` | Dialog Profile/Fingerprint, Kho Proxy, Extensions & Core Manager | Kế hoạch |
| Giai đoạn 3 | Task 3.3 | `feat/ui-native-window-tiling` | Sắp xếp cửa sổ đa nền tảng (Grid / Tile / Cascade) | Kế hoạch |
| Giai đoạn 4 | Task 4.1 | `feat/ext-resource-limiter` | Chặn ảnh/video/font qua CDP & giới hạn tài nguyên RAM/CPU | Kế hoạch |
| Giai đoạn 4 | Task 4.2 | `feat/ext-window-sync` | Đồng bộ thao tác Master/Slave (`IInputHook`) | Kế hoạch |
| Giai đoạn 4 | Task 4.3 | `feat/ext-cloud-sync` | Đồng bộ S3/R2/SFTP, lọc cache (`>= 70%`), distributed lock | Kế hoạch |
| Giai đoạn 4 | Task 4.4 | `feat/ext-automation-packaging` | Cron scheduler, Remote Linux Headless Node, đóng gói `.exe`/`.dmg`/`AppImage` | Kế hoạch |

---

## Quy tắc kỹ thuật & Quy trình Git

Toàn bộ luật bắt buộc nằm tại [AGENTS.md](AGENTS.md):

1. **Zero-Repeat Bugs (Chống lặp lỗi tuyệt đối):** Mọi lỗi (build, runtime, test, edge case) bắt buộc tìm nguyên nhân gốc rễ, sửa triệt để bằng code, bổ sung ít nhất 1 regression test pass 100% và ghi nhận dưới `### Fixed` trong [docs/CHANGELOG.md](docs/CHANGELOG.md).
2. **.NET 8 chỉ chạy trong Docker:** Không cài `.NET SDK` lên máy host; luôn dùng `docker compose run --rm dotnet dotnet ...`.
3. **Git Branching & Approval Gate:** Không commit tính năng trực tiếp lên `main`. Mỗi task tách 1 nhánh riêng (`chore/...`, `feat/...`, `fix/...`, `docs/...`), chỉ push khi build `Release` và test pass 100%, cập nhật `docs/CHANGELOG.md` và chờ duyệt trước khi merge/chuyển task.
4. **Tối giản dependency & Native 100%:** Ưu tiên .NET 8 BCL; 0% Web/WebView trong UI quản lý.
5. **Độc lập nền tảng:** Mọi lời gọi OS API bọc qua interface trong `ManagerProfile.Platform` với `OperatingSystem.IsWindows()` / `IsMacOS()` / `IsLinux()`.
6. **Vệ sinh repository:** Tuyệt đối không commit `bin/`, `obj/`, `publish/`, `*.db*`, `cores/`, `profiles/`, `.runtime-data/`, logs hay secrets.

---

## Ghi chú bảo mật

- **Parameterized SQL 100%** chống SQL injection.
- **Bảo vệ giải nén & đường dẫn:** `CorePathSafety` và `CoreArchiveExtractor` chặn path traversal `..`, đường dẫn tuyệt đối, prefix bypass (`/cores_evil`), Zip-Slip, Tar-Slip và symlink/hardlink thoát root; `UninstallCoreAsync` từ chối xóa trình duyệt hệ thống hoặc thư mục ngoài `cores/`.
- **Cải tiến dự kiến:** Cột `Proxies.Password` trong schema v1 tạm lưu cục bộ cho phạm vi tối giản của Task 1.1; mã hóa bằng OS keychain / DPAPI / libsecret được lên kế hoạch cho phase hardening bảo mật.

---

## Tài liệu & Giấy phép

- [English README](README.md)
- [Quy tắc dự án (`AGENTS.md`)](AGENTS.md)
- [Nhật ký thay đổi (`docs/CHANGELOG.md`)](docs/CHANGELOG.md)
- [Đặc tả tổng thể (`docs/project_spec_master_prompt.md`)](docs/project_spec_master_prompt.md)
- Phát hành theo giấy phép **Apache License 2.0** — xem [LICENSE](LICENSE).
