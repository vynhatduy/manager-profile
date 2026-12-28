# Tài liệu Đóng gói & Phát hành (`ManagerProfile`)

Quy trình tăng số phiên bản, đóng gói cục bộ trong Docker và phát hành tự động qua GitHub Actions, đối chiếu trực tiếp từ `Directory.Build.props`, `scripts/package-*.sh`, `scripts/package-windows.ps1`, `packaging/windows/installer.iss` và `.github/workflows/release.yml`.

> **Ngôn ngữ:** [English](../en/RELEASE_GUIDE.md) | **Tiếng Việt**
>
> **Liên kết nhanh:** [README.vi.md](../../README.vi.md) · [Kiến trúc & Phát triển](ARCHITECTURE_AND_DEV.md) · [Changelog](../CHANGELOG.md)

---

## 1. Quy trình Tăng số Phiên bản (Semantic Versioning)

1. Cập nhật `<Version>` tại **`Directory.Build.props`** (nguồn chân lý duy nhất cho toàn solution và các script đóng gói):
   ```xml
   <Version>1.1.0</Version>
   ```
   Các thuộc tính Release khác đang chuẩn hóa sẵn trong `Directory.Build.props`:
   - `<Product>ManagerProfile</Product>`
   - `<Company>ManagerProfile Contributors</Company>`
   - `<Authors>ManagerProfile Contributors</Authors>`
   - `<PublishReadyToRun Condition="'$(Configuration)' == 'Release'">true</PublishReadyToRun>`
   - `<DebugType Condition="'$(Configuration)' == 'Release'">None</DebugType>`
   - `<DebugSymbols Condition="'$(Configuration)' == 'Release'">false</DebugSymbols>`
   *(Lưu ý: `ManagerProfile.Desktop.csproj` đặt `<AssemblyTitle>ManagerProfile</AssemblyTitle>` và `<OutputType>WinExe</OutputType>`; `ManagerProfile.Node.csproj` đặt `<AssemblyTitle>ManagerProfile Node</AssemblyTitle>`.)*
2. Cập nhật **`docs/CHANGELOG.md`** theo chuẩn [Keep a Changelog](https://keepachangelog.com/en/1.1.0/): chuyển các mục dưới `[Unreleased]` sang section `[<version>] - YYYY-MM-DD` (cùng `Added`, `Changed`, `Fixed`, `Security`, `Removed`).
3. Kiểm tra thêm nếu đổi major/minor: `MainWindowViewModel.FormatVersionBadge` tự đọc phiên bản assembly (`v1.0` fallback khi `version` là `null`); `ProfileEndpoints` tự đọc assembly version (fallback `"1.0.0"`).

---

## 2. Đóng gói Cục bộ qua Docker (Không cần cài `.NET SDK` trên host)

Image `docker/Dockerfile.dotnet` đã cài sẵn `zip` (và script có fallback `python3 -m zipfile`). Nếu vừa cập nhật Dockerfile, build lại image trước:

```bash
docker compose build dotnet
```

### 2.1 Đóng gói 1 lệnh cho Linux + Windows Portable (`scripts/package-all.sh`)

```bash
# Tự đọc <Version> từ Directory.Build.props
docker compose run --rm dotnet ./scripts/package-all.sh

# Hoặc chỉ định phiên bản cụ thể (SemVer, không bắt buộc tiền tố 'v')
docker compose run --rm dotnet ./scripts/package-all.sh 1.0.0
```

Đầu ra tại **`dist/release/`**:

| File artifact | Nội dung đóng gói |
| :--- | :--- |
| `ManagerProfile-v<ver>-linux-x64.tar.gz` | `desktop/`, `node/`, `scripts/build-redroid-arm.sh`, `README.vi.md`, `run-manager-profile.sh`. |
| `ManagerProfile-v<ver>-linux-x64.AppImage` | Sinh tự động khi môi trường Linux có `appimagetool` (dùng `packaging/linux/AppRun`, `manager-profile.desktop`, icon `icon-256.png` & `manager-profile.svg`, `APPIMAGE_EXTRACT_AND_RUN=1`). |
| `ManagerProfile-v<ver>-win-x64-portable.zip` | `desktop/`, `node/`, `README.vi.md`. |
| `SHA256SUMS.txt` | Mã băm SHA-256 của toàn bộ gói phát hành trong `dist/release/`. |

> **Lưu ý về ReadyToRun khi cross-compile:** `.NET 8 crossgen2` trên Linux không hỗ trợ biên dịch ReadyToRun chéo sang `win-x64`. Do đó `scripts/package-all.sh` tự động truyền `-p:PublishReadyToRun=false` khi build `win-x64` từ host Linux (bản `linux-x64` vẫn giữ `PublishReadyToRun=true`). Bản Windows **kèm ReadyToRun đầy đủ** và bộ cài **Inno Setup `.exe`** được build native trên GitHub Actions `windows-latest`.

### 2.2 Đóng gói riêng từng nền tảng

- **Linux (`linux-x64` hoặc `linux-arm64`):**
  ```bash
  ./scripts/package-linux.sh 1.0.0 linux-x64
  ```
- **Windows (`win-x64` — Portable `.zip` + Inno Setup `.exe`):**
  ```powershell
  .\scripts\package-windows.ps1 -Version "1.0.0" -Runtime "win-x64"
  # Thêm -RequireInstaller để báo lỗi nếu chưa cài Inno Setup 6 tại C:\Program Files (x86)\Inno Setup 6\ISCC.exe
  ```
  Cấu hình installer tại `packaging/windows/installer.iss`: `OutputBaseFilename=ManagerProfile-v{#AppVersion}-win-x64-setup`, `PrivilegesRequired=lowest`, `Compression=lzma2/max`, đóng gói cả `node\` và `README.vi.md`, gắn icon `Assets\icon.ico`.
- **macOS (`osx-arm64` / `osx-x64` — `.app` + `.dmg`, chạy trên host macOS có `hdiutil`):**
  ```bash
  ./scripts/package-macos.sh 1.0.0 osx-arm64
  ```
  *(Lưu ý: `scripts/package-macos.sh` xuất ra `artifacts/macos/` và mặc định `VERSION="${1:-0.1.0}"`, nên cần truyền rõ số phiên bản khi gọi.)*

---

## 3. Phát hành Tự động qua GitHub Actions

Workflow: **`.github/workflows/release.yml`** (`Release Packaging (Linux & Windows)`).

### 3.1 Cách kích hoạt

1. **Theo tag `v*` (phát hành chính thức hoặc prerelease):**
   ```bash
   git tag v1.0.0
   git push origin v1.0.0
   ```
   - `prerelease` tự động bật nếu version chứa dấu `-` (ví dụ `v1.1.0-beta.1`).
   - `draft` mặc định `false` khi push tag.
2. **Thủ công (`workflow_dispatch`):**
   - Vào **Actions → Release Packaging (Linux & Windows) → Run workflow**.
   - Tùy chọn nhập `version` (không kèm `v`; để trống sẽ đọc từ `Directory.Build.props`) và chọn `draft` (mặc định `true`).

### 3.2 Các job trong pipeline

| Job | Runner | Nhiệm vụ chính |
| :--- | :--- | :--- |
| `test` | `ubuntu-latest` | Xác thực SemVer, `dotnet restore`, `dotnet build ManagerProfile.sln -c Release --no-restore -warnaserror -p:Version="$VERSION"`, `dotnet test ManagerProfile.sln -c Release --no-build`. |
| `package-linux` | `ubuntu-latest` | Tải `appimagetool-x86_64.AppImage`, chạy `./scripts/package-linux.sh "$VERSION" linux-x64`, kiểm tra & upload `.tar.gz` + `.AppImage`. |
| `package-windows` | `windows-latest` | Cài Inno Setup qua Chocolatey nếu chưa có, chạy `.\scripts\package-windows.ps1 -Version $env:VERSION -Runtime win-x64 -RequireInstaller`, kiểm tra & upload `portable.zip` + `setup.exe`. |
| `release` | `ubuntu-latest` | Gộp toàn bộ artifact vào `release-assets/`, sinh & xác minh `SHA256SUMS.txt` (`sha256sum -c`), tạo GitHub Release bằng `softprops/action-gh-release@v2` (`generate_release_notes: true`). |

### 3.3 Kiểm chứng `SHA256SUMS.txt`

- **Linux / macOS:**
  ```bash
  cd <thu_muc_tai_ve>
  sha256sum -c SHA256SUMS.txt
  ```
- **Windows (PowerShell):**
  ```powershell
  Get-FileHash .\ManagerProfile-v1.0.0-win-x64-setup.exe -Algorithm SHA256
  Get-Content .\SHA256SUMS.txt
  ```
  So sánh giá trị hash trả về (không phân biệt hoa/thường) phải khớp tuyệt đối với dòng tương ứng trong `SHA256SUMS.txt`.

---

## 4. Checklist Nghiệm thu trước khi gắn Tag

- [ ] `<Version>` trong `Directory.Build.props` khớp đúng tag `v<ver>` chuẩn bị đẩy.
- [ ] `docs/CHANGELOG.md` đã ghi nhận đầy đủ tính năng, thay đổi và bản sửa lỗi kèm tên regression test.
- [ ] `docker compose run --rm dotnet dotnet build ManagerProfile.sln -c Release -warnaserror` đạt **0 Warning, 0 Error**.
- [ ] `docker compose run --rm dotnet dotnet test ManagerProfile.sln -c Release --no-build` đạt **100% Pass**.
- [ ] Đã kiểm tra đóng gói cục bộ (`./scripts/package-all.sh <ver>`) xác nhận đủ artifact, **không dính file `.pdb`**, `SHA256SUMS.txt` hợp lệ và dọn sạch `dist/` trước khi commit.
- [ ] `git status` sạch, nhánh đã qua review & merge vào `main`, không commit file runtime (`*.db*`, `profiles/`, `cores/`, `.runtime-data/`).
- [ ] Sau khi GitHub Actions hoàn tất, kiểm tra lại GitHub Release có đủ 5 asset (`.tar.gz`, `.AppImage`, `portable.zip`, `setup.exe`, `SHA256SUMS.txt`) và tải thử xác minh `sha256sum -c`.
