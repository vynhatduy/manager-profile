# ManagerProfile

**English** | [Tiếng Việt](README.vi.md)

[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4)](https://dotnet.microsoft.com/)
[![Avalonia UI](https://img.shields.io/badge/Avalonia%20UI-11.3.11-8B44AC)](https://avaloniaui.net/)
[![SQLite](https://img.shields.io/badge/SQLite-Microsoft.Data.Sqlite%208.0-003B57)](https://learn.microsoft.com/dotnet/standard/data/sqlite/)
[![Docker](https://img.shields.io/badge/Build-Docker%20Only-2496ED)](docker-compose.yml)
[![License](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](LICENSE)

A **cross-platform, local-first, native desktop antidetect browser profile manager** built with **C# / .NET 8**, **Avalonia UI v11+**, **SQLite**, and an embedded **ASP.NET Core Kestrel Minimal API**.

Designed as a self-hosted, full-control alternative to GPM Login with **0% Web / WebView UI** (target `< 80 MB RAM` idle footprint for the manager app) so maximum system memory stays available for running browser profiles.

---

## Table of Contents

- [Core Goals](#core-goals)
- [Current Status](#current-status)
- [Tech Stack](#tech-stack)
- [Architecture](#architecture)
- [Project Structure](#project-structure)
- [Implemented Features](#implemented-features)
- [Database Schema](#database-schema)
- [Getting Started (Docker)](#getting-started-docker)
- [Running Tests](#running-tests)
- [Optional: Running the Native GUI](#optional-running-the-native-gui)
- [Roadmap](#roadmap)
- [Engineering Standards & Git Workflow](#engineering-standards--git-workflow)
- [Security Notes](#security-notes)
- [Documentation & License](#documentation--license)

---

## Core Goals

- **Full Data Ownership (Local-First):** No third-party cloud lock-in. All profiles, metadata, and settings live locally in SQLite plus isolated per-profile directories, with self-hosted cloud sync planned in Phase 4.
- **True Native UI (0% Web/WebView):** No Electron, Tauri, Wails, or embedded browser views for the management UI. Rendered natively with GPU/Skia via Avalonia UI v11+ (`< 80 MB RAM` target when idle).
- **Unified Multi-Browser Support:** Manage 5 Chromium-based browser groups from a single interface:
  1. **Google Chrome** (system browser)
  2. **Microsoft Edge** (system browser)
  3. **Brave Browser** (system browser)
  4. **Cốc Cốc** (system browser)
  5. **Portable Chromium Core** (`fingerprint-chromium` / Ungoogled Chromium managed inside `cores/`)
- **Automation & Operations Ready:** Planned Local Proxy Bridge (silent HTTP/HTTPS/SOCKS5 authentication), embedded Local REST API (CDP endpoints for Playwright/Puppeteer/Python), cross-OS process supervision, window tiling, input synchronization, resource limits, cloud sync, and headless Linux remote nodes.

---

## Current Status

| Branch / Task | Status | Notes |
| :--- | :--- | :--- |
| `chore/repo-setup` | Merged (`main`) | `.gitignore`, `.dockerignore`, Docker `.NET 8 SDK`, `AGENTS.md`, `docs/CHANGELOG.md` |
| **Task 1.1** `feat/native-avalonia-shell` | Merged (`main`) | 7-project solution, SQLite schema (8 tables) + atomic migrations + 7 repositories, Avalonia shell, 41 tests |
| **Task 1.2** `feat/browser-discovery-core` | Merged (`main`) | Cross-OS `IBrowserDetector`, `ICoreManager` (`.zip` / `.tar.gz` / `.tar.xz`, SHA-256), 93 tests passing on `main` |
| **Task 1.3** `feat/profile-storage-fingerprint` | Pushed (awaiting PR merge) | Isolated `IProfileStorageService`, Cookie/Bookmark/Extension I/O, deterministic `IFingerprintGenerator` |
| **Phases 2–4** | Planned | Proxy Bridge, Chromium Launcher, Process Manager, Local REST API, Full UI, Extensions & Packaging |

---

## Tech Stack

| Layer | Technology | Version / Notes |
| :--- | :--- | :--- |
| Runtime & Language | C# / .NET 8 (Native AOT / self-contained friendly) | SDK `8.0.428` (inside Docker) |
| Desktop UI | Avalonia UI + `Avalonia.Themes.Fluent` + `Avalonia.Fonts.Inter` + `Avalonia.Controls.DataGrid` | `11.3.11` |
| MVVM | `CommunityToolkit.Mvvm` | `8.4.2` |
| Database | SQLite via `Microsoft.Data.Sqlite` (custom atomic SQL migrations) | `8.0.*` |
| Archive Decompression | BCL (`ZipFile`, `GZipStream`, `TarReader`) + `SharpCompress` (managed `.xz` only) | `0.50.12` |
| Local API (Phase 2.4) | ASP.NET Core Minimal API (Kestrel, `Microsoft.AspNetCore.App` framework ref) | .NET 8 built-in |
| Testing | xUnit + `Microsoft.NET.Test.Sdk` | `2.9.3` / `17.12.0` |
| Dev Toolchain | Docker + Docker Compose (`mcr.microsoft.com/dotnet/sdk:8.0`, non-root `1000:1000`) | Zero host `.NET` SDK required |

---

## Architecture

`ManagerProfile` follows a **Modular Monolith** architecture with strict separation between domain rules, OS-specific interop, infrastructure, API hosting, and desktop UI.

```mermaid
flowchart TD
    subgraph Host["Host Machine (No .NET SDK Installed)"]
        Docker["Docker Engine & Compose"]
        X11["Optional Host X11 Display"]
    end

    subgraph Container["Docker Dev Container (mcr.microsoft.com/dotnet/sdk:8.0, UID 1000:1000)"]
        Desktop["ManagerProfile.Desktop (Avalonia UI v11+ / MVVM)"]
        Api["ManagerProfile.Api (Embedded Kestrel Local API)"]
        Infra["ManagerProfile.Infrastructure (SQLite, Browsers, Storage, Proxy, Sync)"]
        Platform["ManagerProfile.Platform (Windows / macOS / Linux Interop)"]
        Core["ManagerProfile.Core (Entities, Enums, Interfaces, Validators)"]
        CoreTests["ManagerProfile.Core.Tests (xUnit)"]
        InfraTests["ManagerProfile.Infra.Tests (xUnit Integration)"]
        Nuget["Named Volume: nuget-cache"]
    end

    Docker --> Container
    Desktop -.->|"Optional GUI profile"| X11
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

## Project Structure

```text
ManagerProfile.sln
├── docker/
│   └── Dockerfile.dotnet             # Non-root .NET 8 SDK image with Skia/X11 libs + sqlite3
├── docker-compose.yml                # `dotnet` CLI service + optional `gui` desktop service
├── Directory.Build.props             # Shared net8.0, nullable, implicit usings, deterministic build
├── AGENTS.md                         # Mandatory engineering standards (Zero-Repeat Bugs, Docker-only, Git)
├── .gitignore                        # .NET, Avalonia, IDE, OS, SQLite runtime, cores/, profiles/, secrets
├── .dockerignore                     # Keeps Docker build context minimal
├── docs/
│   ├── CHANGELOG.md                  # Keep a Changelog history
│   └── project_spec_master_prompt.md # Full architecture & 4-phase roadmap specification
├── src/
│   ├── ManagerProfile.Core/          # Entities, enums, models, interfaces, validators, parsers
│   ├── ManagerProfile.Platform/      # OS abstractions (browser paths, file probes, version reader)
│   ├── ManagerProfile.Infrastructure/# SQLite migrations/repositories, BrowserDetector, CoreManager
│   ├── ManagerProfile.Api/           # Embedded Kestrel Local REST API defaults (Task 2.4 target)
│   └── ManagerProfile.Desktop/       # Avalonia UI v11+ native desktop shell (0% Web/WebView)
└── tests/
    ├── ManagerProfile.Core.Tests/    # Fast unit tests for validation, defaults, parsers, safety
    └── ManagerProfile.Infra.Tests/   # Integration tests (SQLite, migrations, mocked HTTP/FS, archives)
```

---

## Implemented Features

### 1. SQLite Storage, Atomic Migrations & Repositories (`Task 1.1`)
- Automatic `PRAGMA foreign_keys = ON`, `PRAGMA busy_timeout = 5000`, and `WAL` journal mode on file-backed databases.
- Versioned, transactional, idempotent `DatabaseMigrator` rejecting duplicate versions and rolling back cleanly on failure.
- Default settings seeded on initialization: `api.port = 19995`, `ui.theme = Dark`, `app.schema_version = 1`.
- 7 parameterized SQL repositories with domain validation (`EntityValidator`), escaped `LIKE` wildcard search, transactional `SetTagsAsync`, and atomic single-default-per-engine enforcement for `BrowserCores`.

### 2. Cross-Platform Browser Discovery (`Task 1.2`)
- `IBrowserDetector` / `BrowserDetector` scans default installation paths (plus `$PATH` on Linux) across **Windows**, **macOS**, and **Linux** for:
  - **Google Chrome**
  - **Microsoft Edge**
  - **Brave Browser**
  - **Cốc Cốc** *(gracefully returns `IsFound = false` without error when absent on Linux)*
- Supports user-configured manual executable path overrides stored in `AppSettings` (`browser.path.<engine>`).
- Safe binary version detection per OS:
  - **Windows:** `FileVersionInfo`
  - **macOS:** `.app/Contents/Info.plist` (`CFBundleShortVersionString` / `CFBundleVersion`) with CLI fallback
  - **Linux:** `<binary> --version` with a `3s` timeout and full process-tree cleanup on timeout or cancellation
- `SyncSystemBrowsersAsync` updates `BrowserCores` (`IsSystemBrowser = true`) while preserving existing `Id` / `IsDefault` flags and never touching `PortableChromium` records.

### 3. Portable Chromium Core Manager (`Task 1.2`)
- `ICoreManager` / `CoreManager` manages multi-version portable browser cores under `<LocalApplicationData>/ManagerProfile/cores` (configurable via `CoreManagerOptions`).
- Streaming download via `HttpClient` with structured `IProgress<CoreDownloadProgress>` stage reporting (`Downloading` → `VerifyingChecksum` → `Extracting` → `Finalizing` → `Completed`).
- Streaming **SHA-256** checksum verification (supports optional `sha256:` prefix and case-insensitive hex); aborts and cleans `.tmp/` immediately on mismatch or HTTP errors.
- Hardened archive extraction (`CoreArchiveExtractor`) supporting **`.zip`**, **`.tar.gz` / `.tgz`**, and **`.tar.xz` / `.txz`** (via managed `SharpCompress` `XZStream` piped into BCL `TarReader`, requiring no external `xz` binary):
  - Zip-Slip / Tar-Slip path traversal blocking
  - Rejection of escaping symlinks and hardlinks
  - Preservation of POSIX executable permissions (`UnixFileMode`) and automatic top-level wrapper folder unwrapping
- Supports atomic overwrite backup-swap, default-version switching, `ReconcileInstalledCoresAsync`, and guarded `UninstallCoreAsync` (refuses to delete system browsers or paths outside `cores/`).

### 4. Avalonia Native Desktop Shell (`Task 1.1`)
- Minimal Dark Fluent window (`ManagerProfile.Desktop`) with `CommunityToolkit.Mvvm` and native `DataGrid`.
- Automatically initializes and migrates the local SQLite database on startup and reports database summary metrics.

---

## Database Schema

All 8 business tables plus `SchemaMigrations` are created by `V001InitialSchema`:

| Table | Purpose & Key Constraints |
| :--- | :--- |
| `Groups` | Profile groups (`Name` `UNIQUE COLLATE NOCASE`, `SortOrder`) |
| `Tags` | Profile tags (`Name` `UNIQUE COLLATE NOCASE`) |
| `Proxies` | Proxy pool (`ProxyType`, `Host`, `Port CHECK (0..65535)`, auth fields, GeoIP, latency, `Status`) |
| `BrowserCores` | System & portable Chromium binaries (`EngineType`, `Version`, `ExecutablePath`, `ChecksumSha256`, `IsSystemBrowser`, `IsDefault`, `IsInstalled`) |
| `Extensions` | Browser extensions metadata (`Name`, `Version`, `Path`, `IsEnabledByDefault`) |
| `Profiles` | Profile configs (`GroupId`/`ProxyId`/`BrowserCoreId` FK `ON DELETE SET NULL`, `BrowserEngine`, `UserDataDir`, `FingerprintSeed`, `FingerprintJson`, `ExtensionIdsJson`, `Status`) |
| `ProfileTags` | Many-to-many join (`PRIMARY KEY (ProfileId, TagId)`, `ON DELETE CASCADE` on both FKs) |
| `AppSettings` | Key/value settings (`Key PK`, `Value`, `UpdatedAt`) |
| `SchemaMigrations` | Applied migration tracking (`Version PK`, `Name`, `AppliedAt`) |

---

## Getting Started (Docker)

> **Important:** You do **not** need to install the `.NET SDK` on your host machine. All `dotnet` commands run inside Docker using a non-root user (`1000:1000`) and a persistent `nuget-cache` volume.

### Prerequisites
- Docker Engine (with Docker Compose v2)
- Git

### 1. Clone the repository
```bash
git clone https://github.com/vynhatduy/manager-profile.git
cd manager-profile
```

### 2. Build the .NET 8 SDK Docker image
```bash
docker compose build dotnet
```

*(If your host UID/GID differs from `1000:1000`, pass `UID=$(id -u) GID=$(id -g)` when building and running.)*

### 3. Restore and build (Release)
```bash
docker compose run --rm dotnet bash -lc '
  dotnet restore ManagerProfile.sln &&
  dotnet build ManagerProfile.sln -c Release --no-restore
'
```

### 4. Inspect the solution or SQLite tools
```bash
docker compose run --rm dotnet dotnet sln ManagerProfile.sln list
docker compose run --rm dotnet dotnet --info
```

---

## Running Tests

Tests run completely **offline** inside Docker using mocked HTTP handlers, mocked filesystem probes, and tiny in-memory/embedded archives (including a 200-byte `.tar.xz` fixture):

```bash
docker compose run --rm dotnet dotnet test ManagerProfile.sln -c Release --verbosity normal
```

Or run after building without rebuilding:

```bash
docker compose run --rm dotnet dotnet test ManagerProfile.sln -c Release --no-build --verbosity normal
```

On the current `main` branch (`7196805`):
- `ManagerProfile.Core.Tests`: **64 / 64 Passed**
- `ManagerProfile.Infra.Tests`: **29 / 29 Passed**
- Total: **93 / 93 Passed** (`0 Warning(s), 0 Error(s)`)

---

## Optional: Running the Native GUI

### Via Docker X11 Forwarding (Linux host)
```bash
docker compose --profile gui run --rm desktop
```

Runtime data created inside Docker is stored under `.runtime-data/ManagerProfile/` (gitignored). You can inspect the initialized SQLite database directly via the container:

```bash
docker compose run --rm dotnet sqlite3 /workspace/.runtime-data/ManagerProfile/manager_profile.db ".tables" "SELECT * FROM SchemaMigrations;"
```

### Via Self-Contained Publish (No host .NET SDK required)
```bash
docker compose run --rm dotnet dotnet publish src/ManagerProfile.Desktop/ManagerProfile.Desktop.csproj \
  -c Release -r linux-x64 --self-contained true -o publish/linux-x64
./publish/linux-x64/ManagerProfile.Desktop
```

---

## Roadmap

Full details live in [docs/project_spec_master_prompt.md](docs/project_spec_master_prompt.md).

| Phase | Task | Branch | Scope | Status |
| :--- | :--- | :--- | :--- | :--- |
| Setup | Governance & Docker | `chore/repo-setup` | `.gitignore`, `.dockerignore`, Docker `.NET 8`, `AGENTS.md`, `CHANGELOG.md` | Done (PR #1) |
| Phase 1 | Task 1.1 | `feat/native-avalonia-shell` | Solution skeleton, SQLite 8-table schema, migrations, repositories, Avalonia shell | Done (PR #2) |
| Phase 1 | Task 1.2 | `feat/browser-discovery-core` | Cross-OS `IBrowserDetector`, `ICoreManager` (`.zip`/`.tar.gz`/`.tar.xz`, SHA-256) | Done (PR #3) |
| Phase 1 | Task 1.3 | `feat/profile-storage-fingerprint` | Isolated `user-data-dir`, clone filter, Cookie/Bookmark/Extension I/O, deterministic Fingerprint | PR pending |
| Phase 2 | Task 2.1 | `feat/local-proxy-bridge` | Async local proxy bridge (HTTP/HTTPS/SOCKS5 auth) & GeoIP/latency checker | Planned |
| Phase 2 | Task 2.2 | `feat/chromium-driver-adapter` | Unified launcher for system browsers (CDP overrides) & portable core flags | Planned |
| Phase 2 | Task 2.3 | `feat/cross-os-process-manager` | Win32 Job Object / POSIX `setpgid`/`killpg`, RAM monitor, leak-free teardown | Planned |
| Phase 2 | Task 2.4 | `feat/local-rest-api` | Embedded Kestrel REST API (`127.0.0.1:19995`), CDP bridge, integration tests | Planned |
| Phase 3 | Task 3.1 | `feat/ui-avalonia-dashboard` | Sidebar, filters, batch start/stop, native `DataGrid`, Dark/Light theme | Planned |
| Phase 3 | Task 3.2 | `feat/ui-profile-proxy-editor` | Profile/Fingerprint dialog, Proxy pool, Extensions & Core Manager screens | Planned |
| Phase 3 | Task 3.3 | `feat/ui-native-window-tiling` | Cross-OS window tiling (Grid / Tile / Cascade) | Planned |
| Phase 4 | Task 4.1 | `feat/ext-resource-limiter` | Per-profile media blocking (CDP) & CPU/RAM limits | Planned |
| Phase 4 | Task 4.2 | `feat/ext-window-sync` | Master/Slave input synchronizer (`IInputHook`) | Planned |
| Phase 4 | Task 4.3 | `feat/ext-cloud-sync` | S3/R2/SFTP sync, cache exclusion (`>= 70%` smaller), distributed lock | Planned |
| Phase 4 | Task 4.4 | `feat/ext-automation-packaging` | Cron scheduler, headless Linux remote node, `.exe`/`.dmg`/`AppImage` packaging | Planned |

---

## Engineering Standards & Git Workflow

All mandatory project rules are documented in [AGENTS.md](AGENTS.md):

1. **Zero-Repeat Bugs Rule:** Every build error, runtime exception, test failure, or edge case must be fixed at its root cause, guarded with defensive code, covered by at least one automated regression test, and recorded under `### Fixed` in [docs/CHANGELOG.md](docs/CHANGELOG.md).
2. **Docker-Only `.NET 8`:** Never install `.NET SDK` on the host machine; always run `dotnet` commands inside Docker (`docker compose run --rm dotnet dotnet ...`).
3. **Git Branching & Approval Gate:** Never commit features directly to `main`. Create one branch per task (`chore/...`, `feat/...`, `fix/...`, `docs/...`), push only after `Release` build and tests pass 100%, update `docs/CHANGELOG.md`, and wait for review before merging into `main` or moving to the next task.
4. **Minimal Dependencies & Native Only:** Prefer .NET 8 BCL; zero Web/WebView in the management UI.
5. **Cross-OS Safety:** Wrap OS-specific APIs behind interfaces in `ManagerProfile.Platform` guarded by `OperatingSystem.IsWindows()` / `IsMacOS()` / `IsLinux()`.
6. **Repository Hygiene:** Never commit build outputs (`bin/`, `obj/`, `publish/`), runtime SQLite databases (`*.db*`), `cores/`, `profiles/`, `.runtime-data/`, logs, or secrets.

---

## Security Notes

- **Parameterized SQL everywhere** to prevent SQL injection.
- **Archive & path traversal hardening:** `CorePathSafety` and `CoreArchiveExtractor` block `..` traversal, absolute entry paths, prefix bypasses (`/cores_evil`), Zip-Slip, Tar-Slip, and escaping symlinks/hardlinks; `UninstallCoreAsync` refuses to delete system browsers or paths outside `cores/`.
- **Planned hardening:** `Proxies.Password` is currently stored locally in SQLite schema v1 to keep Task 1.1 minimal. OS-native secret encryption (DPAPI / Keychain / libsecret) is tracked as a future security enhancement.

---

## Documentation & License

- [Tiếng Việt README](README.vi.md)
- [Engineering Rules (`AGENTS.md`)](AGENTS.md)
- [Changelog (`docs/CHANGELOG.md`)](docs/CHANGELOG.md)
- [Master Specification (`docs/project_spec_master_prompt.md`)](docs/project_spec_master_prompt.md)
- Licensed under the **Apache License 2.0** — see [LICENSE](LICENSE).
