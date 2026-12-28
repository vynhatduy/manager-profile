# Packaging & Release Guide (`ManagerProfile`)

> **Language:** **English** | [Tiếng Việt](../vi/RELEASE_GUIDE.md)
>
> **Quick Links:** [README.md](../../README.md) · [Architecture & Development](ARCHITECTURE_AND_DEV.md) · [Changelog](../CHANGELOG.md)

This guide covers version bumping, local Docker packaging, automated GitHub Actions releases, and checksum verification based directly on `Directory.Build.props`, `scripts/package-*.sh`, `scripts/package-windows.ps1`, `packaging/windows/installer.iss`, and `.github/workflows/release.yml`.

---

## 1. Bumping Versions (Semantic Versioning)

1. Update `<Version>` in **`Directory.Build.props`** (the single source of truth shared across all projects and packaging scripts):
   ```xml
   <Version>1.1.0</Version>
   ```
   Key Release metadata configured in `Directory.Build.props`:
   - `<Product>ManagerProfile</Product>`
   - `<Company>ManagerProfile Contributors</Company>`
   - `<Authors>ManagerProfile Contributors</Authors>`
   - `<PublishReadyToRun Condition="'$(Configuration)' == 'Release'">true</PublishReadyToRun>`
   - `<DebugType Condition="'$(Configuration)' == 'Release'">None</DebugType>`
   - `<DebugSymbols Condition="'$(Configuration)' == 'Release'">false</DebugSymbols>`
   *(Note: `ManagerProfile.Desktop.csproj` sets `<AssemblyTitle>ManagerProfile</AssemblyTitle>` and `<OutputType>WinExe</OutputType>`; `ManagerProfile.Node.csproj` sets `<AssemblyTitle>ManagerProfile Node</AssemblyTitle>`.)*
2. Update **`docs/CHANGELOG.md`** following [Keep a Changelog](https://keepachangelog.com/en/1.1.0/): move items from `[Unreleased]` into `[<version>] - YYYY-MM-DD` grouped under `Added`, `Changed`, `Fixed`, `Security`, or `Removed`.
3. Runtime badges (`MainWindowViewModel.FormatVersionBadge`, fallback `v1.0`) and API health (`ProfileEndpoints`, fallback `"1.0.0"`) read the assembly version automatically.

---

## 2. Local Packaging via Docker (No Host `.NET SDK` Required)

`docker/Dockerfile.dotnet` ships with `zip` preinstalled (and `scripts/package-all.sh` includes a `python3 -m zipfile` fallback). Rebuild the image once if `Dockerfile.dotnet` changed:

```bash
docker compose build dotnet
```

### 2.1 One-Command Packaging for Linux & Windows Portable (`scripts/package-all.sh`)

```bash
# Auto-reads <Version> from Directory.Build.props
docker compose run --rm dotnet ./scripts/package-all.sh

# Or specify an explicit SemVer string (optional leading 'v' is stripped)
docker compose run --rm dotnet ./scripts/package-all.sh 1.0.0
```

Outputs placed in **`dist/release/`**:

| Artifact | Contents |
| :--- | :--- |
| `ManagerProfile-v<ver>-linux-x64.tar.gz` | `desktop/`, `node/`, `scripts/build-redroid-arm.sh`, `README.vi.md`, `run-manager-profile.sh`. |
| `ManagerProfile-v<ver>-linux-x64.AppImage` | Built automatically when `appimagetool` is installed on Linux (uses `packaging/linux/AppRun`, `manager-profile.desktop`, `icon-256.png`, `manager-profile.svg`, and `APPIMAGE_EXTRACT_AND_RUN=1`). |
| `ManagerProfile-v<ver>-win-x64-portable.zip` | `desktop/`, `node/`, `README.vi.md`. |
| `SHA256SUMS.txt` | SHA-256 digests for every artifact in `dist/release/`. |

> **Cross-OS ReadyToRun Note:** .NET 8 `crossgen2` on Linux does not support cross-compiling ReadyToRun images for `win-x64`. Therefore `scripts/package-all.sh` passes `-p:PublishReadyToRun=false` when building `win-x64` from Linux (`linux-x64` retains `PublishReadyToRun=true`). Full native `win-x64` builds **with ReadyToRun** and the **Inno Setup `.exe` installer** are produced on GitHub Actions `windows-latest`.

### 2.2 Per-Platform Scripts

- **Linux (`linux-x64` / `linux-arm64`):**
  ```bash
  ./scripts/package-linux.sh 1.0.0 linux-x64
  ```
- **Windows (`win-x64` — Portable `.zip` + Inno Setup `.exe`):**
  ```powershell
  .\scripts\package-windows.ps1 -Version "1.0.0" -Runtime "win-x64"
  # Pass -RequireInstaller to fail if Inno Setup 6 (C:\Program Files (x86)\Inno Setup 6\ISCC.exe) is missing
  ```
  Installer spec: `packaging/windows/installer.iss` (`OutputBaseFilename=ManagerProfile-v{#AppVersion}-win-x64-setup`, `PrivilegesRequired=lowest`, `Compression=lzma2/max`, bundles `node\` and `README.vi.md`, embeds `Assets\icon.ico`).
- **macOS (`osx-arm64` / `osx-x64` — `.app` + `.dmg`, requires macOS `hdiutil`):**
  ```bash
  ./scripts/package-macos.sh 1.0.0 osx-arm64
  ```
  *(Note: `scripts/package-macos.sh` writes to `artifacts/macos/` and defaults `VERSION="${1:-0.1.0}"`, so pass the version explicitly.)*

---

## 3. Automated GitHub Actions Release Pipeline

Workflow file: **`.github/workflows/release.yml`** (`Release Packaging (Linux & Windows)`).

### 3.1 Triggers

1. **Tag push (`v*`):**
   ```bash
   git tag v1.0.0
   git push origin v1.0.0
   ```
   - Automatically flags `prerelease: true` when the version contains `-` (e.g., `v1.1.0-beta.1`).
   - Publishes immediately (`draft: false`) for tag pushes.
2. **Manual run (`workflow_dispatch`):**
   - Go to **Actions → Release Packaging (Linux & Windows) → Run workflow**.
   - Optionally enter `version` (without leading `v`; blank reads `Directory.Build.props`) and choose `draft` (default `true`).

### 3.2 Pipeline Jobs

| Job | Runner | Responsibilities |
| :--- | :--- | :--- |
| `test` | `ubuntu-latest` | Validate SemVer, `dotnet restore`, `dotnet build ManagerProfile.sln -c Release --no-restore -warnaserror -p:Version="$VERSION"`, `dotnet test ManagerProfile.sln -c Release --no-build`. |
| `package-linux` | `ubuntu-latest` | Fetch `appimagetool-x86_64.AppImage`, run `./scripts/package-linux.sh "$VERSION" linux-x64`, verify and upload `.tar.gz` + `.AppImage`. |
| `package-windows` | `windows-latest` | Install Inno Setup via Chocolatey if missing, run `.\scripts\package-windows.ps1 -Version $env:VERSION -Runtime win-x64 -RequireInstaller`, verify and upload `portable.zip` + `setup.exe`. |
| `release` | `ubuntu-latest` | Download all artifacts into `release-assets/`, generate and verify `SHA256SUMS.txt` (`sha256sum -c`), and publish the GitHub Release via `softprops/action-gh-release@v2` (`generate_release_notes: true`). |

### 3.3 Verifying `SHA256SUMS.txt`

- **Linux / macOS:**
  ```bash
  cd <download_dir>
  sha256sum -c SHA256SUMS.txt
  ```
- **Windows (PowerShell):**
  ```powershell
  Get-FileHash .\ManagerProfile-v1.0.0-win-x64-setup.exe -Algorithm SHA256
  Get-Content .\SHA256SUMS.txt
  ```
  Confirm the computed hash matches the corresponding entry in `SHA256SUMS.txt` (case-insensitive).

---

## 4. Pre-Tag Acceptance Checklist

- [ ] `<Version>` in `Directory.Build.props` matches the upcoming `v<ver>` git tag.
- [ ] `docs/CHANGELOG.md` documents all new features, changes, and bug fixes with regression test names.
- [ ] `docker compose run --rm dotnet dotnet build ManagerProfile.sln -c Release -warnaserror` succeeds with **0 Warnings, 0 Errors**.
- [ ] `docker compose run --rm dotnet dotnet test ManagerProfile.sln -c Release --no-build` passes **100%**.
- [ ] Local packaging (`./scripts/package-all.sh <ver>`) verified: all expected artifacts present, **0 `.pdb` files**, valid `SHA256SUMS.txt`, and `dist/` removed before committing.
- [ ] `git status` is clean, branch merged to `main`, and no runtime files (`*.db*`, `profiles/`, `cores/`, `.runtime-data/`) committed.
- [ ] After CI finishes, confirm all 5 release assets (`.tar.gz`, `.AppImage`, `portable.zip`, `setup.exe`, `SHA256SUMS.txt`) are attached and pass `sha256sum -c`.
