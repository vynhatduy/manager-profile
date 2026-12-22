# ManagerProfile

**English** | [Tiếng Việt](README.vi.md)

[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4)](https://dotnet.microsoft.com/)
[![Avalonia UI](https://img.shields.io/badge/Avalonia%20UI-11.3.11-8B44AC)](https://avaloniaui.net/)
[![SQLite](https://img.shields.io/badge/SQLite-Microsoft.Data.Sqlite%208.0-003B57)](https://learn.microsoft.com/dotnet/standard/data/sqlite/)
[![Docker](https://img.shields.io/badge/Build-Docker%20Only-2496ED)](docker-compose.yml)
[![License](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](LICENSE)

A **cross-platform, local-first, native desktop antidetect browser profile manager** built with **C# / .NET 8**, **Avalonia UI v11+**, **SQLite**, and an embedded **ASP.NET Core Kestrel Minimal API**.

Designed as a self-hosted, full-control alternative to GPM Login with **0% Web / WebView UI** (Skia GPU-rendered native controls, targeting `< 80 MB RAM` idle footprint) so maximum system memory stays available for browser profiles.

---

## Architecture

`ManagerProfile` uses a **Modular Monolith** layout (9 projects in `ManagerProfile.sln`):

| Project | Purpose |
| :--- | :--- |
| `src/ManagerProfile.Core` | Domain entities, enums, validation, deterministic Fingerprint generator, Cron parser, Window layout calculator, archive exclusion rules, interfaces |
| `src/ManagerProfile.Platform` | Cross-OS interop guarded by `OperatingSystem.IsWindows()/IsMacOS()/IsLinux()` (Browser discovery, Win32 Job Objects / POSIX Process Groups, Window Tiling, Win32 LL Input Hooks / POSIX adapters) |
| `src/ManagerProfile.Infrastructure` | SQLite (`V001`–`V003`), repositories, `CoreManager`, `ProfileStorageService`, pure-socket `LocalProxyBridge`, `ChromiumLauncher` + CDP client, `CloudSyncService` (S3/R2 SigV4 + SFTP), `AutomationSchedulerService`, `RemoteNodeClient` |
| `src/ManagerProfile.Api` | Embedded Kestrel Minimal API (`LocalApiServer`, default `127.0.0.1:19995`, optional `X-API-Key` auth mandatory on non-loopback binds) |
| `src/ManagerProfile.Node` | Lightweight headless Linux/VPS daemon host (**zero Avalonia/X11 dependencies**, defaults launches to `--headless=new`) |
| `src/ManagerProfile.Desktop` | Native Avalonia UI v11+ app (`Profiles`, `Proxies`, `Extensions`, `Browser Cores`, `Automation`, `Settings`, Dark/Light themes) |
| `tests/ManagerProfile.Core.Tests` | Unit tests for Domain, Fingerprint consistency, Proxy helpers, Window layout, Window Sync, Cloud rules, Cron parser |
| `tests/ManagerProfile.Infra.Tests` | Integration tests for SQLite `V001`–`V003`, `CoreManager`, `LocalProxyBridge`, `ChromiumLauncher` + mock CDP, `PosixProcessGroupManager`, Local REST API, Cloud Sync S3 SigV4 mock server, Scheduler, Remote Node |
| `tests/ManagerProfile.Desktop.Tests` | Headless ViewModel tests (zero X11 required in Docker) |

---

## Key Features (Phases 1–4 Complete)

- **Multi-Browser Discovery & Portable Core Manager:** Chrome, Edge, Brave, Cốc Cốc + managed Portable Chromium cores (`.zip`/`.tar.gz`/`.tar.xz`, SHA-256 verification, Zip-Slip/Tar-Slip guards).
- **Isolated Storage & Deterministic Fingerprint:** Per-engine/per-profile `user-data-dir`, clone filtering, Cookie (JSON/Netscape) & Bookmark I/O, deterministic SHA-256 + `SplitMix64` hardware presets (OS/UA/GPU/ClientHints/fonts/noise consistency).
- **Local Proxy Bridge & GeoIP Checker:** Pure .NET 8 socket bridge (`127.0.0.1:0`) supporting HTTP, HTTPS, and SOCKS5 (`ATYP = 0x03` DNS-leak safe + RFC 1929 auth), silent credential injection (no auth popup).
- **Cross-OS Process Supervision & Resource Limits:** Win32 Job Objects (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` + `JOB_OBJECT_LIMIT_JOB_MEMORY`), POSIX Process Groups (`setsid`/`killpg` + RSS monitoring), CLI flags & CDP `Network.setBlockedURLs`.
- **Native Desktop UI:** Dashboard DataGrid with real-time RAM & warning badges, Bulk actions, Profile/Fingerprint/Resource Editor, Proxy Bulk Import & Live Check, Extensions, Core Manager, Window Tiling (Auto Grid / N×M / Cascade), Window Synchronizer (Master/Slave), Settings.
- **Self-Hosted Cloud Sync:** Streaming `.tar.gz` archiving excluding `Cache`/`Code Cache`/`GPUCache`/`GrShaderCache`/`DawnCache`/`ShaderCache`/`Crashpad`/`Service Worker/CacheStorage`/`Singleton*` (≥ 70% smaller), AWS S3 / Cloudflare R2 / MinIO (pure BCL SigV4), SFTP (`SSH.NET 2026.0.0`), distributed lock files with lease TTL & Force Unlock.
- **Automation & Remote Headless Nodes:** 5-field Cron Scheduler running external scripts/AI Agents (`MANAGER_PROFILE_API_URL`, `MANAGER_PROFILE_IDS`, `MANAGER_PROFILE_GROUP_ID`) + `ManagerProfile.Node` headless VPS daemon secured with `X-API-Key`.

---

## Getting Started (Docker Only — No Host `.NET SDK` Needed)

```bash
git clone https://github.com/vynhatduy/manager-profile.git
cd manager-profile
docker compose build dotnet
docker compose run --rm dotnet bash -lc 'dotnet build ManagerProfile.sln -c Release && dotnet test ManagerProfile.sln -c Release --no-build'
```

Latest verified test suite (`Release`, `0 Warning(s), 0 Error(s)`):
- `ManagerProfile.Core.Tests`: **160 / 160 Passed**
- `ManagerProfile.Infra.Tests`: **102 / 102 Passed**
- `ManagerProfile.Desktop.Tests`: **24 / 24 Passed**
- **Total: 286 / 286 Passed (100%)**

### Running the Desktop GUI (Linux X11)
```bash
docker compose --profile gui run --rm desktop
```

---

## Local REST API (`http://127.0.0.1:19995`)

All JSON payloads use `snake_case`. When `api_key` is configured (mandatory on non-loopback binds), include header `X-API-Key: <secret>`.

| Method & Endpoint | Description |
| :--- | :--- |
| `GET /api/v1/health` | Service status, version, active session count, listening URL |
| `GET /api/v1/profiles` | List profiles (supports `groupId`, `tag`, `status`, `search`) |
| `GET /api/v1/profiles/{id}` | Retrieve profile details (including `resource_limits`) |
| `POST /api/v1/profiles` | Create profile (auto-generates fingerprint & `user-data-dir` if omitted) |
| `PUT /api/v1/profiles/{id}` | Update profile metadata, proxy, extensions, or `resource_limits` |
| `DELETE /api/v1/profiles/{id}?force=true` | Delete profile (`409` while running unless `force=true`) |
| `POST /api/v1/profiles/{id}/start` | Launch browser (optional `{ "headless": true }`); returns `pid`, `remote_debugging_port`, `ws_endpoint`, `proxy_local_port` |
| `POST /api/v1/profiles/{id}/stop` | Stop browser process tree, proxy bridge & free debugging port |
| `GET /api/v1/profiles/{id}/status` | Live status, `ram_bytes`, `process_count`, `over_memory_limit`, `ws_endpoint` |

---

## Remote Linux Headless Node (`ManagerProfile.Node`)

Run on a Linux VPS without Avalonia/X11:

```bash
./ManagerProfile.Node \
  --host 0.0.0.0 \
  --port 19995 \
  --api-key "your-strong-secret" \
  --allow-non-loopback \
  --headless
```

Environment variable equivalents: `MP_HOST`, `MP_PORT`, `MP_API_KEY`, `MP_ALLOW_NON_LOOPBACK=true`, `MP_DB_PATH`, `MP_PROFILES_DIR`, `MP_CORES_DIR`, `MP_HEADLESS=true`. Add the VPS endpoint and key under **Automation → Remote Nodes** in the Desktop app.

---

## Native Cross-OS Packaging

All packaging templates live in `packaging/` and scripts in `scripts/` (self-contained, 0% WebView):

- **Windows (`win-x64` — `.exe` installer via Inno Setup + Portable `.zip`):**
  ```powershell
  .\scripts\package-windows.ps1 -Version "0.1.0" -Runtime "win-x64"
  ```
- **macOS (`osx-arm64` / `osx-x64` — `.app` bundle + `.dmg`):**
  ```bash
  ./scripts/package-macos.sh 0.1.0 osx-arm64
  ```
- **Linux (`linux-x64` — `AppImage` via `appimagetool` + `.tar.gz` Desktop & Node bundle):**
  ```bash
  ./scripts/package-linux.sh 0.1.0 linux-x64
  ```

---

## SQLite Schema (v3)

Migrations in `ManagerProfile.Infrastructure/Data/Migrations/`:
- **`V001InitialSchema`:** `Groups`, `Tags`, `Proxies`, `BrowserCores`, `Extensions`, `Profiles`, `ProfileTags`, `AppSettings`, `SchemaMigrations`.
- **`V002AddResourceLimits`:** Adds `Profiles.ResourceLimitJson`.
- **`V003AddAutomationScheduler`:** Adds `ScheduledJobs` and `JobExecutionLogs` (`ON DELETE CASCADE`).

---

## Security Notes

- Parameterized SQL everywhere; path traversal / Zip-Slip / Tar-Slip / escaping symlink defenses on core extraction, profile cloning, and cloud sync archiving.
- `LocalApiServer` enforces `X-API-Key` (constant-time `FixedTimeEquals`) whenever binding non-loopback addresses.
- `SSH.NET 2026.0.0` (patched against `GHSA-mggc-4xg6-vcxf` / `GHSA-q939-rpr3-3284`).
- Planned hardening: Proxy passwords, Cloud Sync secrets, and Remote Node API keys are currently stored locally in SQLite (masked with `PasswordChar` in UI); OS keychain / DPAPI / libsecret integration is tracked for security hardening.

---

## License & Docs

- [Tiếng Việt README](README.vi.md)
- [Engineering Standards (`AGENTS.md`)](AGENTS.md)
- [Changelog (`docs/CHANGELOG.md`)](docs/CHANGELOG.md)
- [Master Specification (`docs/project_spec_master_prompt.md`)](docs/project_spec_master_prompt.md)
- Licensed under **Apache License 2.0** — see [LICENSE](LICENSE).
