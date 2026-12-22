# Changelog

All notable changes to **ManagerProfile** will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added
- **`chore/repo-setup` (2026-12-22):**
  - Thiết lập `.gitignore` chuẩn cho .NET 8 / C# / Avalonia / SQLite / IDE / OS / dữ liệu runtime (`cores/`, `profiles/`, `user-data-dir/`, `.runtime-data/`, `*.db*`, logs, secrets).
  - Thiết lập `.dockerignore` tối ưu Docker build context.
  - Thiết lập môi trường phát triển `.NET 8 SDK` hoàn toàn trong Docker (`docker/Dockerfile.dotnet`, `docker-compose.yml` với named volume `nuget-cache`, non-root UID/GID `1000:1000` và GUI profile tùy chọn qua X11).
  - Tạo `AGENTS.md` quy định luật làm việc bắt buộc, nổi bật là **Zero-Repeat Bugs Rule** (mọi lỗi xảy ra phải viết code xử lý tận gốc + regression test pass để không tái diễn + ghi vào `CHANGELOG.md`), quy tắc Docker-only `.NET`, Git branching/push và approval gate tuần tự.
  - Đưa đặc tả dự án `docs/project_spec_master_prompt.md` vào quản lý phiên bản Git.
- **`feat/native-avalonia-shell` — Task 1.1 (2026-12-22):**
  - Khởi tạo `Directory.Build.props` và `ManagerProfile.sln` gồm đúng 7 project theo kiến trúc Modular Monolith (`Core`, `Platform`, `Infrastructure`, `Api`, `Desktop`, `Core.Tests`, `Infra.Tests`).
  - Xây dựng tầng domain `ManagerProfile.Core`: enums (`BrowserEngineType`, `ProxyType`, `ProxyStatus`, `ProfileStatus`), entities (`Profile`, `ProfileGroup`, `Tag`, `ProxyServer`, `BrowserCore`, `BrowserExtension`, `AppSetting`), repository/initializer interfaces và `EntityValidator`.
  - Xây dựng tầng lưu trữ SQLite nhẹ (`Microsoft.Data.Sqlite` `8.0.*`) trong `ManagerProfile.Infrastructure`: `SqliteOptions`, `SqliteConnectionFactory` (tự động bật `PRAGMA foreign_keys = ON`, `busy_timeout = 5000`, `WAL`), `DatabaseMigrator` (transaction nguyên tử, idempotent, chặn trùng version), migration `V001InitialSchema` tạo đủ 8 bảng nghiệp vụ (`Groups`, `Tags`, `Proxies`, `BrowserCores`, `Extensions`, `Profiles`, `ProfileTags`, `AppSettings`) + bảng `SchemaMigrations` + indexes + seed settings mặc định (`api.port=19995`, `ui.theme=Dark`, `app.schema_version=1`).
  - Xây dựng đầy đủ 7 repository parameterized SQL: `SqliteGroupRepository`, `SqliteTagRepository`, `SqliteProxyRepository`, `SqliteBrowserCoreRepository` (đảm bảo tối đa 1 core mặc định trên mỗi engine), `SqliteExtensionRepository`, `SqliteProfileRepository` (có escape ký tự wildcard `LIKE` và transaction cho `SetTagsAsync`), `SqliteAppSettingsRepository`.
  - Khởi tạo placeholder ranh giới kiến trúc tại `ManagerProfile.Platform` (`PlatformInfo`) và `ManagerProfile.Api` (`LocalApiDefaults`).
  - Khởi tạo ứng dụng Desktop native Avalonia UI v11 (`11.3.11`) + `CommunityToolkit.Mvvm` (`8.4.2`) + `DataGrid` (**0% Web/WebView**, Dark Fluent theme, tự chạy migration SQLite khi khởi động).
  - Thêm bộ unit test `ManagerProfile.Core.Tests` (27 tests) và integration test SQLite CRUD/Migration/FK/Constraint `ManagerProfile.Infra.Tests` (14 tests).
- **`feat/browser-discovery-core` — Task 1.2 (2026-12-22):**
  - Bổ sung contracts/models/helpers trong `ManagerProfile.Core`: `CoreArchiveFormat`, `CoreDownloadStage`, `BrowserDetectionResult`, `CorePackageDescriptor`, `CoreDownloadProgress`, `IBrowserDetector`, `ICoreManager`, `BrowserVersionParser`, `CoreArchiveFormatDetector`, `CorePathSafety` (sanitize segment, normalize/validate SHA-256, chống path traversal & prefix bypass).
  - Bổ sung lớp trừu tượng đa nền tảng trong `ManagerProfile.Platform/Browsers`: `PlatformKind`, `CurrentPlatform`, `IFileSystemProbe`, `IBrowserVersionReader`, `DefaultBrowserPaths` (đường dẫn mặc định Windows/macOS/Linux + `$PATH` cho Chrome, Edge, Brave, Cốc Cốc), `SystemFileSystemProbe` (xử lý `UnixFileMode` an toàn), và `ProcessBrowserVersionReader` (Windows `FileVersionInfo`, macOS `Info.plist`, Linux `--version` có timeout `3s` và dọn sạch tiến trình con khi timeout/cancel).
  - Triển khai `BrowserDetector` trong `ManagerProfile.Infrastructure/Browsers`: tự động quét 4 trình duyệt hệ thống (không lỗi khi thiếu Cốc Cốc trên Linux), hỗ trợ đường dẫn thủ công lưu trong `AppSettings` (`browser.path.<engine>`), suy giảm an toàn về `"Unknown"` khi lỗi đọc version, và `SyncSystemBrowsersAsync` giữ nguyên `Id`/`IsDefault` cũng như không đụng tới bản ghi `PortableChromium`.
  - Triển khai `CoreManager`, `CoreManagerOptions` (mặc định `<LocalApplicationData>/ManagerProfile/cores`) và `CoreArchiveExtractor`: tải streaming qua `HttpClient` kèm `IProgress<CoreDownloadProgress>`, kiểm tra SHA-256 streaming (dọn sạch `.tmp/` khi sai lệch/lỗi HTTP), giải nén `.zip` (BCL + khôi phục `UnixFileMode`), `.tar.gz` (`GZipStream` + `TarReader`), `.tar.xz` (`SharpCompress 0.50.12` `XZStream` + `TarReader` — thuần managed C#, không phụ thuộc công cụ `xz` ngoài), chống Zip-Slip/Tar-Slip/symlink escape, tự unwrap thư mục bao ngoài, tự cấp quyền thực thi POSIX, quản lý nhiều phiên bản, chuyển đổi default, ghi đè nguyên tử, `ReconcileInstalledCoresAsync` và bảo vệ `UninstallCoreAsync` (từ chối xóa trình duyệt hệ thống hoặc đường dẫn ngoài `cores/`).
  - Thêm bộ kiểm thử offline/mock trong Docker: `BrowserDiscoveryCoreTests` (37 tests mới, nâng `Core.Tests` lên 64 tests), `BrowserDetectorTests` (8 tests) và `CoreManagerTests` (7 tests, gồm fixture `.tar.xz` 200-byte nội bộ và security tests Zip-Slip/Tar-Slip/symlink escape; nâng `Infra.Tests` lên 29 tests). Tổng cộng **93 / 93 tests pass**.
- **`docs/bilingual-readme` (2026-12-22):**
  - Thêm tài liệu `README.md` chi tiết bằng **tiếng Anh** (mặc định trên GitHub) và `README.vi.md` bằng **tiếng Việt** có nút chuyển ngôn ngữ ở đầu trang, sơ đồ kiến trúc Mermaid, bảng tech stack, schema SQLite 8 bảng, hướng dẫn build/test/GUI hoàn toàn trong Docker, lộ trình 4 giai đoạn, quy tắc kỹ thuật (`AGENTS.md`) và ghi chú bảo mật.
- **`feat/profile-storage-fingerprint` — Task 1.3 (2026-12-22):**
  - Bổ sung enums, models & interfaces trong `ManagerProfile.Core`: `FingerprintOs`, `WebRtcPolicy`, `CookieFormat`, `FingerprintProfile` (hỗ trợ JSON round-trip), `BrowserCookie`, `BookmarkNode`, `BookmarkDocument`, `IFingerprintGenerator`, `IProfileStorageService`.
  - Triển khai `HardwarePresets`, `FingerprintConsistencyValidator` và `FingerprintGenerator`: sinh Fingerprint xác định (deterministic) theo `Seed` + `TargetOs` + `EngineType` + `BrowserVersion` bằng SHA-256 + `SplitMix64` (không dùng `string.GetHashCode()`), đảm bảo đồng bộ UA, `NavigatorPlatform`, `Sec-CH-UA`/`Sec-CH-UA-Platform`, Screen/Viewport, WebGL Vendor/Renderer, Font theo OS, Canvas/Audio/ClientRects noise `(0, 1)`, `HardwareConcurrency`, `DeviceMemoryGb` ∈ `{2, 4, 8, 16}`, `WebRtcPolicy`, `Timezone`, `Locale`/`AcceptLanguage`.
  - Triển khai `ProfileStorageOptions`, `CookieSerializer` (Import/Export JSON tương thích EditThisCookie & Playwright `storageState.json`, Netscape `cookies.txt` có `#HttpOnly_` và comment handling), `BookmarkSerializer` (Chromium `Bookmarks` JSON lồng thư mục) và `ProfileStorageService` trong `ManagerProfile.Infrastructure/Storage`:
    - Cô lập `user-data-dir` theo `<ProfilesRoot>/<engine>/<profileId>`.
    - Clone tự động bỏ qua `Cache`, `Code Cache`, `GPUCache`, `GrShaderCache`, `SingletonLock`, `SingletonSocket`, `SingletonCookie`, symlink lỗi/dangling hoặc trỏ ra ngoài root (tránh lỗi `FileNotFoundException` và file khóa tiến trình).
    - Quản lý danh sách Extension gắn với từng profile đồng bộ vào `Profiles.ExtensionIdsJson` và đối chiếu `Extensions` trong SQLite.
  - Thêm bộ kiểm thử: `FingerprintGeneratorTests` (7 tests gồm fuzz matrix **4.500 tổ hợp** 300 seeds × 3 OS × 5 engines; nâng `Core.Tests` lên 71 tests) và `ProfileStorageServiceTests` (5 tests; nâng `Infra.Tests` lên 34 tests). Tổng cộng **105 / 105 tests pass**.

### Fixed
- **CS0246 thiếu `Xunit` global using trong test projects (Task 1.1):** Khi biên dịch lần đầu `ManagerProfile.Core.Tests` và `ManagerProfile.Infra.Tests`, thiếu `<Using Include="Xunit" />` dẫn tới không nhận diện `Fact`/`Theory`/`Assert`/`IAsyncLifetime`. Đã thêm `<Using Include="Xunit" />` trực tiếp vào cả hai file `.csproj` test; bảo vệ bởi toàn bộ 41 tests build & pass trong Docker.
- **CS1593 sai số tham số lambda trong `DatabaseMigrationTests` (Task 1.1):** `StubMigration` nhận `Func<SqliteConnection, SqliteTransaction, Task>` nhưng test `DatabaseMigrator_RejectsDuplicateMigrationVersions` truyền `_ => Task.CompletedTask`. Đã sửa thành `(_, _) => Task.CompletedTask`; bảo vệ bởi test `DatabaseMigrator_RejectsDuplicateMigrationVersions`.
- **Sai thứ tự sắp xếp ASCII trong kiểm tra danh sách bảng SQLite (Task 1.1):** SQLite `ORDER BY name` dùng binary collation (`'T'` < `'s'`), nên `ProfileTags` đứng trước `Profiles`. Đã sửa `DatabaseMigrationTests.InitializeAsync_CreatesAllEightRequiredTablesAndMigrationTable` sắp xếp mảng kỳ vọng bằng `StringComparer.Ordinal` khớp chính xác collation mặc định của SQLite.
- **CS1628 dùng tham số `ref` trong lambda tại `BookmarkSerializer` (Task 1.3):** `.Select(c => ToChromiumNode(c, ref nextId))` không hợp lệ trong C#. Đã thay bằng vòng lặp `ToChromiumNodes(List<BookmarkNode>, ref int)` rõ ràng và giảm cấp phát closure; bảo vệ bởi test `ProfileStorageServiceTests.Bookmarks_ImportExport_AndValidation`.

### Security
- Ghi chú cho giai đoạn sau: cột `Proxies.Password` trong schema v1 tạm lưu cục bộ phục vụ phạm vi tối giản của Task 1.1; sẽ cân nhắc mã hóa bằng OS keychain / DPAPI / libsecret ở phase hardening bảo mật.
