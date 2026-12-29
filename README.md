# ManagerProfile

**English** | [Tiếng Việt](README.vi.md)

🌐 **Website & Documentation (English / Tiếng Việt):** [https://vynhatduy.github.io/manager-profile/](https://vynhatduy.github.io/manager-profile/)

📖 **Wiki:** [github.com/vynhatduy/manager-profile/wiki](https://github.com/vynhatduy/manager-profile/wiki) · ⬇️ **Download:** [Latest release](https://github.com/vynhatduy/manager-profile/releases/latest) · 💬 **Discussions:** [github.com/vynhatduy/manager-profile/discussions](https://github.com/vynhatduy/manager-profile/discussions)

[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4)](https://dotnet.microsoft.com/)
[![Avalonia UI](https://img.shields.io/badge/Avalonia%20UI-11.3.11-8B44AC)](https://avaloniaui.net/)
[![SQLite](https://img.shields.io/badge/SQLite-Microsoft.Data.Sqlite%208.0-003B57)](https://learn.microsoft.com/dotnet/standard/data/sqlite/)
[![Docker](https://img.shields.io/badge/Build-Docker%20Only-2496ED)](docker-compose.yml)
[![License](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](LICENSE)
[![CI](https://github.com/vynhatduy/manager-profile/actions/workflows/ci.yml/badge.svg)](https://github.com/vynhatduy/manager-profile/actions/workflows/ci.yml)

A **cross-platform, local-first, native desktop platform** for managing **Antidetect Browser** profiles and **Box Cloud Phone** devices (Android / iOS), built with **C# / .NET 8**, **Avalonia UI v11+**, **SQLite**, and an embedded **ASP.NET Core Kestrel Minimal API**.

**0% Web / WebView UI** — rendered natively with Skia (targeting `< 80 MB RAM` idle footprint) so maximum host memory stays available for browser sessions and Android containers.

![ManagerProfile dashboard](assets/dashboard.png)

---

## Documentation (`docs/en/`)

| Document | Overview |
| :--- | :--- |
| [docs/en/API_REFERENCE.md](docs/en/API_REFERENCE.md) | Embedded Local REST API (`/api/v1/health`, `/api/v1/profiles/*`, `/api/v1/phones/*`), enums, HTTP error codes, and Python/Node.js recipes (Playwright, Puppeteer, ADB/Appium). |
| [docs/en/USER_GUIDE.md](docs/en/USER_GUIDE.md) | Linux/Windows installation, First-Run Setup, Antidetect Browser workflows, RAM modes, Proxy/Cookie/Extension management, Cloud Sync, Automation & Box Cloud Phone UI guide. |
| [docs/en/MAINTENANCE_AND_OPS.md](docs/en/MAINTENANCE_AND_OPS.md) | On-disk storage tree, SQLite migrations `V001`–`V011`, backup/restore runbook, `AppSettings` keys, Redroid Docker/ARM/zRAM/KSM operations, and troubleshooting table. |
| [docs/en/ARCHITECTURE_AND_DEV.md](docs/en/ARCHITECTURE_AND_DEV.md) | 9-project Modular Monolith diagram, core flows, `IPhoneProvider`/`ICloudStorageProvider` plugin guides, Docker-only build/test workflow, and Avalonia UI guard rules. |
| [docs/en/RELEASE_GUIDE.md](docs/en/RELEASE_GUIDE.md) | Version bumping, Docker & per-OS packaging scripts, GitHub Actions automated release pipeline (`v*`), `SHA256SUMS.txt` verification, and pre-tag checklist. |
| [docs/CHANGELOG.md](docs/CHANGELOG.md) | Versioned change history and regression test notes (Keep a Changelog). |

*(Looking for Vietnamese documentation? See [README.vi.md](README.vi.md) and [`docs/vi/`](docs/vi/API_REFERENCE.md).)*

---

## Solution Architecture (9 Projects)

| Project | Role |
| :--- | :--- |
| `src/ManagerProfile.Core` | Pure .NET 8 BCL domain entities, enums, validation, deterministic Fingerprint & Mobile Device Spec generators (`LuhnHelper`, `MobileDevicePresets`), Cron parser, Window layout calculator, archive exclusions, interfaces |
| `src/ManagerProfile.Platform` | OS interop wrapped behind `OperatingSystem.IsWindows()/IsMacOS()/IsLinux()` (browser discovery, Win32 Job Objects / POSIX Process Groups, Linux `Pss:` memory reader, Window Tiling, Win32 LL Input Hooks) |
| `src/ManagerProfile.Infrastructure` | SQLite (`V001`–`V011`), repositories, `CoreManager`, `BrowserDependencyService`, `ProfileStorageService`, `LocalProxyBridge`, `ChromiumLauncher` + CDP, `CloudSyncService` (S3/R2 SigV4 + SFTP), `PhoneManagerService`, `SimulatedPhoneProvider`, `RedroidDockerPhoneProvider`, `ScrcpyLauncher`, `AutomationSchedulerService`, `RemoteNodeClient` |
| `src/ManagerProfile.Api` | Embedded Kestrel Minimal API (`LocalApiServer`, default `127.0.0.1:19995`, constant-time `X-API-Key` auth mandatory on non-loopback binds; 24 routes across Browser & Cloud Phone) |
| `src/ManagerProfile.Node` | Lightweight headless Linux VPS daemon (**zero Avalonia/X11 dependencies**, defaults browser launches to `--headless=new`) |
| `src/ManagerProfile.Desktop` | Native Avalonia UI v11+ app (`Profiles`, `Cloud Phone`, `Proxies`, `Extensions`, `Automation & Nodes`, `Settings`, Light default / Dark theme) |
| `tests/ManagerProfile.Core.Tests` | Unit tests for Domain, Fingerprint, Mobile presets, Proxy helpers, Window Layout/Sync, Cloud rules, Cron parser, Phone app catalog |
| `tests/ManagerProfile.Infra.Tests` | Integration tests for SQLite `V001`–`V011`, `CoreManager`, `LocalProxyBridge`, `ChromiumLauncher` + mock CDP, Process Manager, Browser & Phone REST API, Redroid provider, Scrcpy launcher, Cloud Sync S3 SigV4, Scheduler, Remote Node |
| `tests/ManagerProfile.Desktop.Tests` | Headless ViewModel & AXAML guard tests (`ZERO_HARDCODED_COLORS`, `AppIcon`, input alignment, Cloud Phone UI — no X11 required) |

---

## Key Features

### Antidetect Browser
- **5 Engines & Lazy Core Download:** `PortableChromium` (`ungoogled-chromium` / `fingerprint-chromium` `148.0.7778.215`), Chrome, Edge, Brave, and Cốc Cốc with SHA-256 verification and Zip-Slip/Tar-Slip/symlink defenses. Missing cores download lazily on first **Open**.
- **Isolated Storage & Deterministic Fingerprinting:** `<profiles_root>/<profile_id>/<engine_type>/` layout, system browser config directory guard, Cookie (JSON/Netscape) & Bookmark I/O, SHA-256 + `SplitMix64` deterministic presets, and real-binary version alignment.
- **RAM Optimization Presets & Active Purge:** `Standard`, `Balanced` (default, auto-purge `90s`), and `UltraLowRam` (auto-purge `45s`) using CDP `Memory.forciblyPurgeJavaScriptMemory` (+ Win32 `EmptyWorkingSet`), with manual **Free RAM now** action and Linux `Pss:` measurement.
- **Local Proxy Bridge & GeoIP:** Pure .NET 8 socket bridge supporting HTTP, HTTPS, and SOCKS5 (`ATYP = 0x03` DNS-leak safe + RFC 1929) with silent auth injection (no credential popup).
- **Window Tools & Automation:** Auto Grid / N×M / Cascade tiling, Window Synchronizer (native hook on Windows), 5-field Cron Scheduler (`MANAGER_PROFILE_API_URL`, `MANAGER_PROFILE_IDS`, `MANAGER_PROFILE_GROUP_ID`), and headless `ManagerProfile.Node` VPS control.
- **Self-Hosted Cloud Sync:** Streaming `.tar.gz` archiving excluding caches/locks (`≥ 70%` smaller), AWS S3 / Cloudflare R2 / MinIO (pure BCL SigV4), SFTP (`SSH.NET 2026.0.0`), lease-based distributed locking & Force Unlock.

### Box Cloud Phone
- **Dual Ready Backends + Extensible Slots:** Built-in `Simulated` (Android & iOS, zero Docker needed, pure C# `PurePngRenderer`) and `RedroidDocker` (real Android containers on Linux with kernel `binder` and auto `/dev/dri` GPU acceleration), plus 4 Phase 2 adapter slots (`LocalAdbBox`, `LocalIosBox`, `CloudApi`, `CustomHttp`).
- **Scrcpy 60 FPS & Virtual Screen Window:** Automatic `scrcpy` launching (compatible with both `1.25` `-b` and `2.x`) alongside `VirtualPhoneScreenWindow` (tap/swipe/text/hardware keys, PNG capture, Telemetry, APK installer, Event Log).
- **Phone RAM Modes & 11 Bootstrap Apps:** `Standard`, `Balanced` (`720×1280`, `--memory=1536m`), and `UltraLowRam` (`540×960`, `low_ram=true`, `--memory=1152m`). First-boot app catalog ships 11 apps (5 direct download: Cromite x86_64, F-Droid, Aurora Store, APKPure, Telegram; 6 local APK/store: Chrome, Facebook, TikTok, Instagram, Shopee, Zalo) with `.apk`/`.xapk`/`.apkm` split APK support, shared APK store detection, and retry banner.

---

## Build & Test (Docker Only — No Host `.NET SDK` Needed)

```bash
git clone https://github.com/vynhatduy/manager-profile.git
cd manager-profile
docker compose build dotnet
docker compose run --rm dotnet dotnet build ManagerProfile.sln -c Release -warnaserror
docker compose run --rm dotnet dotnet test ManagerProfile.sln -c Release --no-build
```

Latest verified test results (`Release`, **`0 Warning(s), 0 Error(s)`**):
- `ManagerProfile.Core.Tests`: **230 / 230 Passed**
- `ManagerProfile.Desktop.Tests`: **94 / 94 Passed**
- `ManagerProfile.Infra.Tests`: **201 / 201 Passed**
- **Total: 525 / 525 Passed (100%)**

---

## Local REST API (`http://127.0.0.1:19995`)

All JSON payloads use `snake_case`; enums serialize using their C# names (`PascalCase`). Include `X-API-Key: <secret>` when API key auth is enabled (mandatory for non-loopback binds). See [docs/en/API_REFERENCE.md](docs/en/API_REFERENCE.md) for all 24 routes and runnable Python/Node.js examples.

| Group | Routes |
| :--- | :--- |
| Health | `GET /api/v1/health` |
| Antidetect Browser | `GET/POST /api/v1/profiles`, `GET/PUT/DELETE /api/v1/profiles/{id}`, `POST .../start`, `POST .../stop`, `GET .../status` |
| Box Cloud Phone | `GET /api/v1/phones/providers`, `GET /api/v1/phones/app-catalog`, `GET/POST /api/v1/phones`, `GET/PUT/DELETE /api/v1/phones/{id}`, `POST .../start`, `POST .../stop`, `POST .../reboot`, `GET .../status`, `GET .../apps`, `POST .../apps/install`, `POST .../input`, `GET .../screenshot` (`image/png`) |

---

## Native Cross-OS Packaging (`v1.1.1`)

```bash
# Build Linux (.tar.gz + optional .AppImage) and Windows Portable (.zip) + SHA256SUMS.txt inside Docker
docker compose run --rm dotnet ./scripts/package-all.sh 1.1.1
```

- **Linux (`linux-x64`):** `./scripts/package-linux.sh 1.1.1 linux-x64`
- **Windows (`win-x64`):** `.\scripts\package-windows.ps1 -Version "1.1.1" -Runtime "win-x64"` *(native ReadyToRun + Inno Setup `.exe` built on GitHub Actions `windows-latest`)*
- **macOS (`osx-arm64` / `osx-x64`):** `./scripts/package-macos.sh 1.1.1 osx-arm64`
- **CI/CD:** Push tag `v*` or run `workflow_dispatch` on [`.github/workflows/release.yml`](.github/workflows/release.yml). Full details in [docs/en/RELEASE_GUIDE.md](docs/en/RELEASE_GUIDE.md).

---

## SQLite Schema (`V001`–`V011`)

Migrations in `src/ManagerProfile.Infrastructure/Data/Migrations/`:
- `V001InitialSchema` (`Groups`, `Tags`, `Proxies`, `BrowserCores`, `Extensions`, `Profiles`, `ProfileTags`, `AppSettings`, `SchemaMigrations`)
- `V002AddResourceLimits` (`Profiles.ResourceLimitJson`)
- `V003AddAutomationScheduler` (`ScheduledJobs`, `JobExecutionLogs`)
- `V004AddStartupUrls` (`Profiles.StartupUrlsJson`)
- `V005AddCloudPhones` (`PhoneProviders`, `PhoneProfiles`, `PhoneProfileTags` + 5 built-in providers)
- `V006AddRedroidProvider` (seeds `Android Docker (Redroid)`)
- `V007AddPhoneRamModeAndBootstrapApps` (`PhoneProfiles.RamMode`, `BootstrapAppsJson`, `InstalledBootstrapAppsJson`)
- `V008AddProxyRotateUrl` (`Proxies.RotateIpUrl`, `Proxies.LastRotatedAtUtc`)
- `V009AddProfileSoftDelete` (`Profiles.DeletedAtUtc` + index, trash retention setting)
- `V010AddVpnProfilesAndNetworkMode` (`VpnProfiles` table, `Profiles.NetworkMode`, `Profiles.VpnProfileId`)
- `V011AddVpnProviders` (`VpnProviders` table, `VpnProfiles.ProviderId`/`ExternalId` + partial unique index)

---

## Security Notes & License

- Parameterized SQL everywhere; path traversal / Zip-Slip / Tar-Slip / symlink defenses across archive extraction, cloning, and Cloud Sync.
- `LocalApiServer` enforces constant-time `X-API-Key` checks on non-loopback binds.
- `SSH.NET 2026.0.0` (patched against `GHSA-mggc-4xg6-vcxf` / `GHSA-q939-rpr3-3284`).
- Planned hardening: Proxy credentials, Cloud Sync secrets, and Remote Node API keys are currently stored locally in SQLite (`AppSettings`); OS keychain integration is planned.
- Engineering standards: [AGENTS.md](AGENTS.md) · Master specification: [docs/project_spec_master_prompt.md](docs/project_spec_master_prompt.md)
- Licensed under **Apache License 2.0** — see [LICENSE](LICENSE).

## Code Signing Policy

- Release artifacts are built exclusively by GitHub Actions from tagged source in this public repository; locally built binaries are never distributed as official releases.
- Windows artifacts (installer and portable builds) are the only artifacts submitted for code signing. An application to the [SignPath Foundation](https://signpath.org) free open-source code signing program was submitted on 2026-12-29; until it is approved, Windows downloads are unsigned and may show an "unknown publisher" warning — always verify downloads against `SHA256SUMS.txt` on the [releases page](https://github.com/vynhatduy/manager-profile/releases).
- Roles: author, reviewer and approver for signing requests is the sole maintainer, Vy Nhật Duy ([@vynhatduy](https://github.com/vynhatduy)).
- Suspected tampered binaries or signing misuse: report privately via [GitHub Security Advisories](https://github.com/vynhatduy/manager-profile/security/advisories/new) (see [SECURITY.md](SECURITY.md)).
