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

### Fixed
- **CS0246 thiếu `Xunit` global using trong test projects (Task 1.1):** Khi biên dịch lần đầu `ManagerProfile.Core.Tests` và `ManagerProfile.Infra.Tests`, thiếu `<Using Include="Xunit" />` dẫn tới không nhận diện `Fact`/`Theory`/`Assert`/`IAsyncLifetime`. Đã thêm `<Using Include="Xunit" />` trực tiếp vào cả hai file `.csproj` test; bảo vệ bởi toàn bộ 41 tests build & pass trong Docker.
- **CS1593 sai số tham số lambda trong `DatabaseMigrationTests` (Task 1.1):** `StubMigration` nhận `Func<SqliteConnection, SqliteTransaction, Task>` nhưng test `DatabaseMigrator_RejectsDuplicateMigrationVersions` truyền `_ => Task.CompletedTask`. Đã sửa thành `(_, _) => Task.CompletedTask`; bảo vệ bởi test `DatabaseMigrator_RejectsDuplicateMigrationVersions`.
- **Sai thứ tự sắp xếp ASCII trong kiểm tra danh sách bảng SQLite (Task 1.1):** SQLite `ORDER BY name` dùng binary collation (`'T'` < `'s'`), nên `ProfileTags` đứng trước `Profiles`. Đã sửa `DatabaseMigrationTests.InitializeAsync_CreatesAllEightRequiredTablesAndMigrationTable` sắp xếp mảng kỳ vọng bằng `StringComparer.Ordinal` khớp chính xác collation mặc định của SQLite.

### Security
- Ghi chú cho giai đoạn sau: cột `Proxies.Password` trong schema v1 tạm lưu cục bộ phục vụ phạm vi tối giản của Task 1.1; sẽ cân nhắc mã hóa bằng OS keychain / DPAPI / libsecret ở phase hardening bảo mật.
