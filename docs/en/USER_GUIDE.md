# Installation & User Guide (`ManagerProfile`)

> **Language:** **English** | [Tiếng Việt](../vi/USER_GUIDE.md)
>
> **Quick Links:** [README.md](../../README.md) · [REST API Reference](API_REFERENCE.md) · [Maintenance & Troubleshooting](MAINTENANCE_AND_OPS.md) · [Architecture & Development](ARCHITECTURE_AND_DEV.md)

This guide walks operators through installing, configuring, and using **ManagerProfile** (0% Web/WebView, native Avalonia UI). Because the current desktop UI displays Vietnamese labels, each UI control is shown as **English Label (`Vietnamese UI Label`)** so you can follow along effortlessly on the live app.

---

## 1. System Requirements & Installation

### 1.1 Basic Requirements

- **Operating System:** Linux x64 (Ubuntu / Linux Mint / Debian with X11 or Wayland) or Windows 10/11 x64. *(A macOS packaging script is available at `scripts/package-macos.sh`, though no automated macOS CI release job is enabled yet.)*
- **Memory & Disk:** The desktop app itself runs natively on Skia (targeting `< 80 MB RAM` idle). Allow extra disk space for portable browser cores, isolated `user-data-dir` folders, and Docker Redroid images/data if using real Android containers.
- **Optional tools for real Android Cloud Phones (Linux):** Docker Engine, `binder` kernel module, `adb`, and `scrcpy` (`sudo apt install -y adb scrcpy`).

### 1.2 Installing & Running on Linux (`linux-x64`)

Choose either release artifact produced by `scripts/package-linux.sh`:

1. **AppImage (`ManagerProfile-v<ver>-linux-x64.AppImage`):**
   ```bash
   chmod +x ManagerProfile-v1.0.0-linux-x64.AppImage
   ./ManagerProfile-v1.0.0-linux-x64.AppImage
   ```
   *(If FUSE is unavailable, prefix with `APPIMAGE_EXTRACT_AND_RUN=1`.)*

2. **Tarball (`ManagerProfile-v<ver>-linux-x64.tar.gz`):**
   Contains `desktop/`, `node/`, `scripts/build-redroid-arm.sh`, `README.vi.md`, and `run-manager-profile.sh`.
   ```bash
   tar -xzf ManagerProfile-v1.0.0-linux-x64.tar.gz
   cd ManagerProfile-v1.0.0-linux-x64
   ./run-manager-profile.sh
   ```

### 1.3 Installing & Running on Windows (`win-x64`)

1. **Inno Setup Installer (`ManagerProfile-v<ver>-win-x64-setup.exe`):**
   - Run the installer (no admin elevation required; `PrivilegesRequired=lowest`).
   - Optionally create a desktop shortcut and launch the app. The installation folder also includes `node\` containing `ManagerProfile.Node.exe`.
2. **Portable ZIP (`ManagerProfile-v<ver>-win-x64-portable.zip`):**
   - Extract to a writable folder, open `desktop\`, and launch `ManagerProfile.Desktop.exe`. *(The `node\` subfolder contains `ManagerProfile.Node.exe`.)*

### 1.4 First-Run Setup (`FirstRunSetupDialog`)

On first launch (when `app.profiles_root_configured` is not `"true"` or the saved directory is no longer writable), the mandatory **First-Run Setup (`Thiết lập lần đầu — ManagerProfile`)** dialog appears:

1. The path box is read-only to prevent typos; click **Choose folder... (`Chọn thư mục...`)** or **Use suggested default (`Dùng đường dẫn mặc định gợi ý`)**.
2. Click **Confirm & Start (`Xác nhận & Bắt đầu`)**. The app creates the directory if missing and writes a temporary probe file (`.mp-write-probe-*`) to verify write access before opening the workspace.
3. **Exit app (`Thoát ứng dụng`)** closes cleanly without saving settings.

### 1.5 Sidebar Navigation

The collapsible left sidebar exposes the 6 active pages:

- **Profiles (`Hồ sơ`):** Antidetect browser profile manager.
- **Cloud Phone (`Cloud Phone`):** Android / iOS device manager and control window.
- **Proxy Pool (`Kho Proxy`):** Bulk import, Live/GeoIP checks, and group assignment.
- **Extensions (`Extensions`):** Unpacked Chromium extension library.
- **Automation & Nodes (`Automation & Nodes`):** Cron scheduler (`Tác vụ Cron`) and headless Linux VPS nodes (`Remote Node`).
- **Settings (`Cài đặt`):** Light/Dark theme, Local API port, storage directories, and Cloud Sync.

The bottom card shows live counters (`Tổng hồ sơ`, `Đang chạy`, `Proxy Live`, `Phones: X/Y`), Local API status (`API: 127.0.0.1:19995`), and the theme toggle (**Dark mode (`Nền tối`)** / **Light mode (`Nền sáng`)** — **Light** is the default).

---

## 2. Managing Antidetect Browsers (`Hồ sơ`)

### 2.1 Creating Profiles

Click **Create Profile (`Tạo hồ sơ`)** in the top toolbar to open 3 creation modes:

1. **Custom Profile (`Tạo hồ sơ tùy chỉnh`):** opens the **Right Slide-over Drawer** with a 5-icon anchor rail:
   - **1. Basic (`Cơ bản`):** Required Profile Name *(up to 100 chars with live counter)*, Group (`Nhóm`), Tags (`Thẻ`), Remark (`Ghi chú`), and **Open URL (`URL mở sẵn`)** — enter one `http://` or `https://` URL per line and click `+` to normalize.
   - **2. Cookie (`Cookie`):** Paste directly or **Import/Export file (`Nhập file` / `Xuất file`)** in `JSON (EditThisCookie / Playwright)` or `Netscape (cookies.txt)` format; **Paste (`Dán`)** and **Clear (`Xóa`)** buttons.
   - **3. Network (`Mạng (Direct / Proxy / VPN)`):** Choose one of 3 isolated network modes: `Direct (Trực tiếp)`, `Proxy` (`From Pool` or `Quick Manual`), or **`VPN (VPN (Tùy chọn))`** (pick an entry from **VPN Vault**, click **`Kiểm tra kết nối`**, or open **`Mở Kho VPN`**). The section header keeps **`Tự cấu hình VPN (1 chạm)`** (picks the least-used `Live` VPN or provisions Cloudflare WARP if the vault is empty). Directly below the VPN selector you also have:
     - **`Tạo WARP mới (1 chạm)`**: always provisions a brand-new **Cloudflare WARP** config dedicated to this profile (suggested name `WARP - <Profile Name>`, stored encrypted as `enc:v1:`) and selects it immediately.
     - **`+ Tạo VPN tại chỗ`**: opens a compact inline panel to pick a `.conf`/`.txt` file, insert one of 6 built-in templates via **`Chèn cấu hình mẫu`**, or paste WireGuard `.conf` / `vless://`, `vmess://`, `trojan://`, `ss://` URIs, with an optional **`Kiểm tra kết nối (Check Live) ngay sau khi tạo`** toggle. Clicking **`Tạo & gắn vào Profile`** saves it encrypted, attaches it to the profile, and syncs **`Kho VPN`** immediately.
   - **4. Preferences & Resources (`Tùy chọn & Tài nguyên`):**
     - **Block images (`Chặn ảnh`)**, and for Brave: **Disable Brave Shields & Rewards (`Tắt Brave Shields & Rewards`)**.
     - Expand **More settings (`Cài đặt thêm`)**: `Chặn Video / Audio (Media)`, `Chặn Font chữ nặng`, `Tắt tăng tốc GPU`, **RAM optimization mode (`Chế độ tối ưu RAM`)**, **Auto memory purge (`Tự động giải phóng RAM định kỳ`)**, purge interval (`Chu kỳ xả RAM`), CPU priority (`Mức ưu tiên CPU`), memory limit in MB (`Giới hạn RAM MB`, `0` = unlimited), extra blocked URL patterns (`URL pattern chặn thêm`, e.g., `*doubleclick.net*`), and unpacked Extensions checklist.
     - **Data Sync (`Đồng bộ dữ liệu`)** card: toggle **Prefer Cloud Sync (`Ghi nhớ ưu tiên đồng bộ Cloud`)**.
   - **5. Fingerprint (`Fingerprint`):** Select one of the 5 engines, target OS (`Windows` / `macOS` / `Linux`), quick User-Agent refresh (**`Đổi nhanh`**), bottom **Randomize Fingerprint (`Ngẫu nhiên Fingerprint`)** button, and 4 accordions:
     - Region & Network (`Khu vực & Mạng`: Timezone, Language, WebRTC policy).
     - Display & Graphics (`Hiển thị & Đồ họa`: WebGL Vendor/Renderer, Canvas Noise/Real, ClientRects Noise/Real).
     - Audio & Device (`Âm thanh & Thiết bị`: AudioContext Noise/Real, Fingerprint Seed).
     - Hardware & Advanced (`Phần cứng & Nâng cao`: CPU Cores, Device Memory GB).
   - The drawer header provides **Quick Auto-Configure (`Tự cấu hình nhanh`)** to auto-fill a name (if empty), pick the best engine, balance the least-used live proxy, and generate a consistent fingerprint.

2. **One-click Random Profile (`Tạo nhanh ngẫu nhiên 1 chạm`):** instantly creates a UUID-named profile with the best available engine and consistent fingerprint.

3. **Batch Quick Create 1–50 (`Tạo nhanh hàng loạt (1–50)` — `QuickAutoProfileDialog`):** set **Count (`Số lượng (1–50)`)**, optional **Name Prefix (`Tiền tố tên`)**, **Group (`Nhóm`)**, **Browser (`Trình duyệt`)**, and **Proxy Mode (`Chế độ gán Proxy`)** (balances least-used live proxies automatically).

### 2.2 Five Browser Engines & Lazy Dependency Download

| UI Label | `BrowserEngineType` | Notes |
| :--- | :--- | :--- |
| **Core nhẹ** | `PortableChromium` | `ungoogled-chromium` / `fingerprint-chromium` (`148.0.7778.215`) supporting native C++ `--fingerprint*` flags (Brand, Platform, GPU Vendor/Renderer, Canvas/Audio/ClientRects noise, CPU, RAM). |
| **Chrome** | `Chrome` | Google Chrome. |
| **Edge** | `Edge` | Microsoft Edge. |
| **Brave** | `Brave` | Brave Browser (Shields & Rewards disabled by default for cleaner automation). |
| **Cốc Cốc** | `CocCoc` | Cốc Cốc Browser. |

- **Lazy Download on First Open:** Creating a profile never forces an immediate download. If the browser is not yet present locally, the row shows a badge **`Chưa tải gói <Engine>`**. On the first click of **Open (`Mở`)**, the **`Đang mở trình duyệt...`** dialog (`DependencyDownloadDialog`) tracks: Checking → Downloading (`XX% — MB / total MB`) → Verifying SHA-256 → Extracting → Registering → Launching. Click `X` anytime to cancel and clean up temp files.
- **OS Differences:**
  - **Linux (`linux-x64`):** All 5 engines download portable archives (`.zip`, `.tar.xz`, `.deb`) directly into `cores/`.
  - **Windows / macOS:** `Core nhẹ` installs as a portable package (`win-x64` `.zip` / `osx-arm64` `.dmg`). The 4 system browsers (`Chrome`, `Edge`, `Brave`, `Cốc Cốc`) download official installers to `downloads/browsers/` for manual installation (no silent admin install).

### 2.3 RAM Optimization Presets & Active Memory Purge

Under `ProfileEditorDialog` → **Preferences & Resources (`Tùy chọn & Tài nguyên`)** → **More settings (`Cài đặt thêm`)** → **RAM mode (`Chế độ tối ưu RAM`)**:

| UI Label | Enum | Chromium Flags Applied | Default Purge Interval |
| :--- | :--- | :--- | :--- |
| **Standard (`Tiêu chuẩn`)** | `Standard` | No forced `--renderer-process-limit` or `--js-flags` (unless `MaxMemoryMb` is set). | `0` (disabled) |
| **Balanced (`Cân bằng (Khuyên dùng)`)** | `Balanced` *(default)* | `--js-flags=--max-old-space-size=384 --optimize-for-size`, `--process-per-site`, `--renderer-process-limit=2`, 32 MB disk cache / 16 MB media cache, `--enable-features=HighEfficiencyModeAvailable`. | `90s` |
| **Ultra Low RAM (`Siêu tiết kiệm`)** | `UltraLowRam` | `--js-flags=--max-old-space-size=256 --optimize-for-size`, `--process-per-site`, `--renderer-process-limit=1`, `--disable-site-isolation-trials`, 20 MB disk cache / 10 MB media cache, `--disable-extensions-file-access-check`, adds `--disable-extensions` when no extensions are attached. | `45s` |

- **Automatic Memory Purge:** sends CDP `Memory.forciblyPurgeJavaScriptMemory` (falling back to `HeapProfiler.collectGarbage`) to open page targets. On Windows, it also calls Win32 `EmptyWorkingSet` across the Job Object.
- **Manual Purge:** on a running row, open **`⋮`** → **Free RAM now (`Giải phóng RAM ngay`)**, or multi-select rows and click **`Giải phóng RAM ngay`** in the bulk footer bar.
- The **System (`Hệ thống`)** column reports live RAM (measured on Linux via `Pss:` from `/proc/<pid>/smaps_rollup` to avoid double-counting shared pages) and displays a warning icon when exceeding `MaxMemoryMb`.

### 2.4 Proxy Pool & Optional VPN Vault (`Kho Proxy & VPN`)

The page is organized into two tabs: **Proxy Pool (`Kho Proxy`)** and **VPN Vault (`Kho VPN`)**.

#### `Kho VPN` Tab (Per-Profile Userspace `sing-box` Tunnel)
- **No system-wide TUN, no Root/Admin required:** Each VPN-enabled profile spawns an isolated `sing-box` (`v1.11.15`) process bound to `127.0.0.1:<port>` (mixed HTTP/SOCKS5) and passes `--proxy-server` to Chromium, so multiple profiles run distinct VPN/Proxy/Direct IPs concurrently.
- **Importing configs & Templates:** Click **Add VPN (`+ Thêm VPN`)** to load a **WireGuard `.conf`** file (**`Chọn file .conf...`**), insert one of 6 built-in templates via **`Chèn cấu hình mẫu`** (WireGuard, VLESS Reality, VLESS WS+TLS, VMess WS+TLS, Trojan TLS, Shadowsocks SIP002), or paste `.conf` content / multiple URI lines (`vless://`, `vmess://`, `trojan://`, `ss://`).
- **1-Click Cloudflare WARP:** Click **`Tạo nhanh 1 chạm (Cloudflare WARP)`** on the toolbar to generate a pure-C# X25519 keypair, register a WARP device, and save the encrypted WireGuard `.conf` straight to the vault.
- **Providers & Sync (`Nhà cung cấp & Đồng bộ`):** Open the collapsible panel to add **Subscription URL** (supports both Base64 and plaintext multi-line URIs with deduped upsert), **Mullvad** (syncs WireGuard relays from your account number), or **Cloudflare WARP** (optional WARP+ license key), trigger **`Đồng bộ ngay`**, or import **ProtonVPN `.conf` / `.zip`** bundles (Zip-Slip protected, with a link to open the ProtonVPN download page).
- **Security:** `RawConfigOrUri`, `SubscriptionUrl`, and `ApiKeyOrToken` are encrypted in SQLite via `ISecretProtector` (`enc:v1:`); temporary `sing-box` JSON configs are created with `chmod 600` (POSIX) and deleted immediately when the tunnel stops or the app exits.
- **Live check & Kill-Switch:** Supports single **`Check Live`** and batch **`Check Live hàng loạt`**. With `proxy.kill_switch_enabled` enabled, unreachable VPN tunnels block browser launch to prevent real IP leaks.
- **Lazy `sing-box` download:** Binary lookup checks `vpn.singbox_binary_path` → `<cores_dir>/vpn/sing-box/` → `$PATH`; if missing, launching a VPN profile opens the progress dialog to download and extract the pinned release safely.

#### `Kho Proxy` Tab

- **Accepted bulk import formats** (one per line; blank lines and `#` comments are skipped):
  - `IP:Port` *(defaults to HTTP)*
  - `IP:Port:Username:Password` *(defaults to HTTP)*
  - `http://ip:port:user:pass`, `https://ip:port:user:pass`, `socks5://ip:port:user:pass`
  - `http://user:pass@ip:port`, `https://user:pass@ip:port`, `socks5://user:pass@ip:port`
  - IPv6 syntax `[host]:port`.
- **Actions:** **Import (`Nhập Proxy`)**, **Check All (`Kiểm tra tất cả`)**, **Check Selected (`Kiểm tra proxy đã chọn`)**, **Assign to Group (`Gán vào nhóm`)**, and **Delete Selected (`Xóa đã chọn`)**.
- **Rotating Proxies (`Link đổi IP` / `Đổi IP`):** Select any proxy row, enter an `http://` or `https://` rotation hook, and click **Save Rotate URL (`Lưu Link đổi IP`)**. Click **Rotate IP (`Đổi IP`)** on the row (or **`Đổi IP Proxy`** from a profile's **`⋮`** menu) to trigger rotation and refresh exit IP, Country/Timezone, and latency automatically.
- **Proxy Kill-Switch (Fail-Closed):** Enabled by default in **Settings (`Cài đặt`) → `Proxy Kill-Switch`**. Launching a proxied profile is blocked if the proxy is unreachable, times out (8s), or fails authentication, preventing real IP leaks.
- **Silent Auth:** Authenticated proxies and `socks5://` upstreams run through `LocalProxyBridge` on loopback, preventing browser credential popups.

### 2.5 Extensions (`Extensions`)

1. Open **Extensions (`Extensions`)** from the sidebar.
2. Click **Choose folder... (`Chọn thư mục...`)** and select an unpacked extension directory containing `manifest.json`.
3. Optionally enter a custom name and toggle **Enabled by default (`Bật mặc định`)**.
4. Click **Add Extension (`Thêm Extension`)**, then assign it per profile under `ProfileEditorDialog` → `Tùy chọn & Tài nguyên` → `Cài đặt thêm`.

### 2.6 Advanced Workflows

- **Window Tiling:** Click the grid icon in the **Profiles** toolbar and choose **Auto Grid (`Tự động chia lưới (Auto Grid)`)**, **Custom Grid (`Lưới tùy chỉnh (N × M)`)**, or **Cascade (`Xếp tầng (Cascade)`)**.
- **Window Synchronizer (`Đồng bộ cửa sổ`):** Click the link icon beside the grid menu, pick a **Master (`Cửa sổ chính`)**, check **Slaves (`Cửa sổ phụ`)**, select events (`Nhấp chuột`, `Di chuyển chuột`, `Cuộn`, `Bàn phím`), set **Jitter Min/Max ms** (`0–5000 ms`), and start syncing.
  > **OS Compatibility:** Native adapters are implemented for **Windows** (Win32 hooks), **Linux X11** (`libX11`/`libXtst` — pure **Wayland** sessions or missing `DISPLAY` display a clear guidance banner asking to switch to Xorg/X11), and **macOS** (`CoreGraphics CGEventTap` — requires *System Settings → Privacy & Security → Accessibility* permission).
- **Cloud Sync (S3 / Cloudflare R2 / MinIO / SFTP):**
  1. Go to **Settings (`Cài đặt`)** → enable **`Cloud Sync (S3 / Cloudflare R2 / SFTP)`**.
  2. Pick `S3 / Cloudflare R2 / MinIO` or `SFTP / VPS`, verify `ID máy` and lock lease duration (`30–86400s`), and fill credentials. Optionally enable **End-to-End Encryption (`Mã hóa đầu-cuối (E2E AES-256-GCM)`)** with a passphrase (off by default for legacy archive compatibility). Click **Test Connection (`Kiểm tra kết nối`)** → **Save (`Lưu cài đặt`)**.
  3. On **Profiles**, use row menu **`⋮`** (`Cloud Push`, `Cloud Pull`) or **More (`Thêm`)** (`Cloud Push đã chọn`, `Cloud Pull đã chọn`, `Mở khóa Cloud đã chọn` for Force Unlock). Profiles must be **Stopped** before push/pull.
- **Local REST API Key (`X-API-Key`):** In **Settings (`Cài đặt`) → `Chung & Local API (REST)`**, toggle **Require `X-API-Key`**, **Show/Hide (`Hiện`/`Ẩn`)**, **Generate (`Tạo khóa`)** a 256-bit key, and **Copy (`Sao chép`)**. Changes apply immediately after saving.
- **Trash & Restore (`Thùng rác (N)`):**
  - Clicking **Delete (`Xóa`)** or **Move to Trash (`Chuyển vào Thùng rác`)** moves the profile to the **`Thùng rác (N)`** tab while **preserving `user-data-dir`** (cookies/sessions).
  - Inside **`Thùng rác (N)`**, use **Restore (`Khôi phục`)**, **Delete Permanently (`Xóa vĩnh viễn`)**, or **Empty Trash (`Dọn sạch Thùng rác`)** with confirmation.
  - Configure auto-purge retention under **Settings (`Cài đặt`) → `Thùng rác & Bảo trì bộ nhớ đệm`** (`trash.retention_days`, default `30` days, `0` = disabled).
- **Bulk Import / Export (`CSV` & `JSON`):**
  - Use **`+ Tạo hồ sơ ▾`** or **More (`Thêm ▾`)** → **Import CSV / JSON... (`Nhập CSV / JSON...`)**. The pure BCL RFC 4180 CSV parser accepts flexible column aliases from GPM Login / BitBrowser / AdsPower (`profile_name`, `browser`, `open_url`, `note`, `cookie`/`cookies`), auto-creates missing Groups/Tags/Proxies, generates consistent fingerprints, and imports cookies when present.
  - Export selected profiles (or all active profiles) via **`Thêm ▾`** or the bulk bar **`Xuất ▾`** menu: **Export JSON with Cookies (`Xuất JSON (kèm Cookie)...`)**, **Export JSON (`Xuất JSON...`)**, and **Export CSV (`Xuất CSV...`)**.
- **One-Click Cache Cleaner:**
  - Use **Clean Cache (`Dọn Cache`)** from a stopped profile's **`⋮`** menu, from the bulk action bar, or **Clean All Caches (`Dọn Cache toàn hệ thống`)** in **Settings (`Cài đặt`)**. Only removes regenerable cache directories (`Cache`, `Code Cache`, `GPUCache`, `GrShaderCache`, `DawnCache`, `ShaderCache`, `Crashpad`, `Service Worker/CacheStorage`), skips running profiles, and preserves Cookies, Local Storage, IndexedDB, Login Data, Bookmarks, Preferences, and Extensions.
- **Auto-Assign Proxy (`Gắn Proxy tự động`):**
  - Available in the **Profiles** bulk bar (**`Gắn Proxy tự động ▾`**) and in **Proxies (`Kho Proxy`)** (`Gắn Proxy tự động`), with strategies **Unused Only (`Chưa dùng (1-1)`)** and **Least Used Balanced (`Cân bằng ít dùng nhất`)** (Online non-Direct proxies only).
- **Fast Cookie Actions (No Browser Launch Required):**
  - Row **`⋮`** menu provides **Import Cookie... (`Nhập Cookie...`)** and **Export Cookie... (`Xuất Cookie...`)** supporting JSON and Netscape `cookies.txt` (soft-blocked while running).
  - Bulk bar **`Xuất ▾` → `Xuất Cookie hàng loạt...`** exports each selected stopped profile to `<safe_name>_<shortId>.json` in the chosen folder.
- **Automation & Remote Nodes (`Automation & Nodes`):**
  - **Cron Jobs (`Tác vụ Cron`):** Click **New Job (`Tạo Job mới`)**, enter Name, 5-field Cron expression (e.g., `*/30 * * * *`), Target Group, Executable (`python3`, `node`, etc.), Arguments, Working Directory, and Timeout (`5–86400s`). Executed scripts receive `MANAGER_PROFILE_API_URL`, `MANAGER_PROFILE_IDS`, and `MANAGER_PROFILE_GROUP_ID`. Use **Run Now (`Chạy ngay`)** to test immediately and inspect results under Execution Logs.
  - **Remote Nodes (`Remote Node`):** Click **Add Node (`Thêm Node mới`)**, configure Name, Base URL (`http://<vps-ip>:19995`), and `X-API-Key`, then **Test Connection (`Kiểm tra kết nối`)**, **Load Profiles (`Tải danh sách hồ sơ`)**, and **Start/Stop (`Bắt đầu` / `Dừng`)** remotely (with optional **Headless (`Chạy headless`)**).
  - **Batch Runner (`Chạy hàng loạt`):** Select multiple profiles (**`Chọn hết`** / **`Bỏ chọn`**), choose a script (`python3`/`node`/`/bin/sh`), configure **Max Concurrency (`Số luồng đồng thời`, `1–20`)**, **Timeout per Profile (`Timeout / hồ sơ (giây)`)**, and **Auto Start & Stop Browser (`Tự mở & đóng trình duyệt`)** (always stops in `finally` even on failure/timeout). Scripts receive `MP_PROFILE_ID`, `MP_PROFILE_NAME`, `MP_API_URL`, `MP_API_KEY`, `MP_DEBUG_PORT`, `MP_WS_ENDPOINT`, plus `{profile_id}`, `{ws_endpoint}`, `{debug_port}` template placeholders. Monitor per-profile progress and filter/copy/clear real-time stdout/stderr logs, or press **Stop All (`Dừng tất cả`)**.
- **Automatic App Updates (Top Banner & `Cài đặt` → `Cập nhật ứng dụng`):**
  - On startup (when **Auto-check on startup (`Tự động kiểm tra bản cập nhật khi khởi động`)** is enabled), `ManagerProfile` waits briefly and checks GitHub Releases in the background (`15s` timeout, never blocks startup when offline). You can also toggle **Include pre-releases (`Bao gồm bản thử nghiệm (pre-release)`)** or customize **`Nguồn cập nhật (Feed URL)`**.
  - When a newer unskipped release is found, a compact **Update Banner** appears above the workspace with **Download & Update (`Tải & Cập nhật`)**, **Skip This Version (`Bỏ qua bản này`)**, and **Dismiss (`Đóng`)**. Clicking **Download & Update** starts downloading immediately without switching tabs and opens a **fixed full-width bottom progress bar** across every tab (`% • MB • MB/s`, indeterminate during SHA-256 verification with **Cancel** disabled).
  - Once verified (`Stage = Ready`), the bottom bar automatically shows **`Khởi động lại & Cập nhật`** (plus **`Để sau`** to hide the bar while keeping it ready in **Settings**). Failures and cancellations display the Vietnamese reason with **`Thử lại`** and **`Đóng`**.
  - In **Settings (`Cài đặt`)** (**single-column full-width layout** with a **horizontal sub-navigation tab bar** across 5 tabs — **`Chung`**, **`Cloud Sync`**, **`Bảo trì`**, **`Cập nhật`**, **`Chẩn đoán`** — and a sticky full-width **Save (`Lưu cài đặt`)** footer), the **`Cập nhật ứng dụng`** card is synchronized with the bottom bar and shows the dynamic current SemVer version (also shown on the Sidebar header badge and bottom status strip), last checked timestamp, release date, package size, an expanded scrollable **Release Notes** panel, **`Tự động khởi động lại để áp dụng ngay sau khi tải xong`** toggle (`update.auto_apply_after_download`, default `true` — still confirms if active sessions are running), **Download Update (`Tải bản cập nhật`)** (hidden once 100% downloaded), **Cancel (`Hủy tải`)**, **Open Download Folder (`Mở thư mục tải về`)**, **Skip This Version (`Bỏ qua phiên bản này`)**, and **Restart & Update (`Khởi động lại & Cập nhật`)** (the Sidebar update pill opens directly on the **`Cập nhật`** tab when an update is available, and switches to **`Khởi động lại vX.Y.Z`** once downloaded):
    - *Linux `.AppImage`*: sets `chmod +x`, generates detached `apply-update.sh` (logged to `apply-update.log`) to wait for PID exit, backs up the old binary to `.bak`, swaps in the new binary, and relaunches cleanly without touching `profiles/`, `phones/`, `manager_profile.db`, or `.secret.key`.
    - *Windows `setup.exe`*: launches the installer and shuts down the app cleanly so files can be updated.
    - *Linux `.tar.gz` / Windows `portable.zip`*: safely extracts to `staging/`; whenever the app directory is writable (supporting both nested `desktop/` + `node/` and flat publish layouts), generates a detached updater script (`apply-update.sh` / `apply-update.cmd`, logged to `apply-update.log`) that overwrites program files while excluding user data (`profiles/`, `phones/`, `updates/`, `database.db*`, `manager_profile.db*`, `.secret.key`) and relaunches automatically; falls back to manual instructions only when the install directory is read-only.
    - If browser profiles or Cloud Phones are running, an inline confirmation banner warns you and stops all active sessions cleanly during shutdown.
- **System Diagnostics (`Cài đặt` → `Chẩn đoán hệ thống`):**
  - Click **Refresh Report (`Làm mới báo cáo`)** to inspect version, OS/Arch, Local API status, disk space, and `CrashLogger` tail; **Scan & Clean `SingletonLock` (`Quét & Dọn khóa SingletonLock`)** to safely remove stale lock files on stopped profiles only; **Copy Report (`Sao chép báo cáo`)** or **Clear Old Logs (`Xóa log cũ`)**.

---

## 3. Managing Box Cloud Phones (`Cloud Phone`)

### 3.1 Built-in Providers (`Nhà cung cấp (Providers)`)

Click **Providers (`Nhà cung cấp (Providers)`)** on the **Cloud Phone** page to inspect status and run **Test Connection (`Kiểm tra kết nối`)**:

| Provider | Status Badge | OS Support | Notes |
| :--- | :--- | :--- | :--- |
| **`Simulated (Giả lập cục bộ)`** | **Ready (`Sẵn sàng`)** | Android & iOS | Local simulator persisting state in `phones/<id>/state.json` and rendering PNGs via `PurePngRenderer` — zero Docker or hardware needed. |
| **`Android Docker (Redroid)`** | **Ready (`Sẵn sàng`)** | Android only | Real Android container via Docker (Linux with `binder`, optional `/dev/dri` GPU and `scrcpy`). Configure `ImageName`, `GpuMode` (`auto`/`host`/`guest`), `Scrcpy FPS` (`15–120`), `Bitrate (-b)`, default Scrcpy launch, and lightweight resolution (`720×1280 @ 320dpi`) directly in the modal. |
| `Local ADB Box (Giai đoạn 2)` | Stage 2 (`Giai đoạn 2`) | Android | Adapter slot for physical ADB phone boxes. |
| `Local iOS Box (Giai đoạn 2)` | Stage 2 (`Giai đoạn 2`) | iOS | Adapter slot for physical iOS devices. |
| `Cloud Phone API (Giai đoạn 2)` | Stage 2 (`Giai đoạn 2`) | Android & iOS | Adapter slot for third-party cloud phone APIs. |
| `Custom HTTP Provider (Giai đoạn 2)` | Stage 2 (`Giai đoạn 2`) | Android & iOS | Adapter slot for custom HTTP backends. |

### 3.2 Creating Cloud Phones

Click **Create Phone (`Tạo Phone`)**:
- **Quick Create Android (`Tạo nhanh Android (1 chạm)`):** prefers `Android Docker (Redroid)` when enabled (falls back to `Simulated` if disabled).
- **Quick Create iOS (`Tạo nhanh iOS (1 chạm)`):** always uses `Simulated`.
- **Custom Drawer (`Tạo tùy chỉnh (Drawer)` — `PhoneEditorDrawer`)** with **5 sections**:
  1. **Basic Info (`1. Thông tin cơ bản`):** Name *(UUID v4 if blank)*, OS (`Android` / `iOS` — locked after creation), Provider, Group, Tags, Notes.
  2. **Network (`2. Mạng (Trực tiếp / Proxy / VPN)`):**
     - Choose **Direct (`Trực tiếp`)**, **Proxy (`Proxy`)**, or **VPN (`VPN`)** from the shared **VPN Vault** (userspace `sing-box` bound to the Docker bridge / `host.docker.internal` for Redroid containers).
     - In **VPN** mode, quick actions provide **Auto-Configure VPN (1-click)** (`Tự cấu hình VPN (1 chạm)` — picks the least-used live VPN or provisions Cloudflare WARP), **Create New WARP (1-click)** (`Tạo WARP mới (1 chạm)`), **Check (`Kiểm tra`)**, and **Open VPN Vault (`Mở Kho VPN`)**.
     - **Fail-Closed Kill-Switch:** if the VPN tunnel is unreachable or dies during pre-flight verification, launching the Cloud Phone is blocked with a clear Vietnamese error message; stopping the phone or exiting the app tears down its `sing-box` tunnel cleanly.
     - **Advanced (Collapsed by default) — Simulated SIM & GPS:** contains the **Enable Simulated SIM (`Bật mô phỏng SIM (Nâng cao)`)** toggle (defaults to **OFF** so clean VPN/Proxy setups do not inject `gsm.sim.operator.*` carrier props) along with Carrier, MCC, MNC, and GPS Latitude/Longitude fields.
  3. **Hardware & Software Spec (`3. Cấu hình phần cứng & phần mềm`):** Device Preset (10 Android, 6 iOS models), Seed, **Randomize (`Random cấu hình`)**, and OS-isolated **Advanced Fields (`Thông số chuyên sâu`)**:
     - Android: `IMEI` (15-digit Luhn validated), `Android ID`, `Serial Number`, `Security Patch`, `Build Fingerprint`.
     - iOS: `Model Identifier`, `iOS Serial Number`, `UDID`, `IDFA`, `IDFV`.
  4. **RAM Optimization Mode (`4. Mức độ tiết kiệm RAM (Android / Redroid)`):**
     - **Standard (`Tiêu chuẩn`):** native/override resolution, no `--memory` cap.
     - **Balanced (`Cân bằng (Khuyên dùng)` — default):** caps at `720×1280 @ 320dpi`, `heapgrowthlimit=192m`, `heapsize=384m`, `--memory=1536m`, disables 3 animation scales after boot.
     - **Ultra Low RAM (`Siêu tiết kiệm`):** `540×960 @ 240dpi`, `ro.config.low_ram=true`, `heapgrowthlimit=128m`, `heapsize=256m`, `--memory=1152m`, disables 3 animation scales after boot.
  5. **Bootstrap Apps (`5. Ứng dụng cài lần đầu`):**
     The built-in catalog includes **11 apps** labeled with availability badges:
     - **Direct Download (`Tải trực tiếp`):** `Cromite (Chromium x86_64)`, `F-Droid`, `Aurora Store`, `APKPure`, `Telegram`.
     - **Local APK Required (`Cần .apk cục bộ`):** `Google Chrome`, `Facebook` *(ARM)*, `TikTok` *(ARM)*, `Instagram` *(ARM)*, `Shopee` *(ARM)*, `Zalo` *(ARM)*.
     - **Found in Store (`Có sẵn trong kho`):** auto-detected when you drop `.apk`/`.xapk`/`.apkm` files into `<profiles_root>/downloads/apks/<packageId>/`.
     - Quick buttons: **Open APK Store (`Mở kho APK`)**, **Basic Pack (`Bộ cơ bản` — ticks `Cromite + Aurora Store + F-Droid`)**, **Clear All (`Bỏ chọn hết`)**, and per-row **Pick APK (`Chọn .apk`)** accepting `*.apk`, `*.xapk`, `*.apkm`.
     - Apps carrying the amber **`ARM`** badge require `libndk_translation` on x86_64 Redroid hosts (see [MAINTENANCE_AND_OPS.md](MAINTENANCE_AND_OPS.md)).

> **Non-fatal Bootstrap Failures:** If an app fails to install on first boot, the phone still reaches **Running (`Đang chạy`)**. A prominent warning banner appears above the table with Vietnamese error details and a **Retry pending apps (`Thử cài lại app chưa xong`)** button.

> **Automatic Environment Setup for `Android Docker (Redroid)`:** Clicking **`▶ Mở`** for the first time (or when the Docker daemon is stopped, Linux `binder` module is missing, or the Redroid image has not been pulled yet) automatically opens a 4-step progress dialog (`1. Kiểm tra Docker` → `2. Thiết lập môi trường` → `3. Tải hệ điều hành Android` → `4. Khởi chạy máy`) with live `%` and byte metrics, a safe **Cancel (`Hủy`)** button, and a **Retry (`Thử lại`)** button if privilege elevation (`pkexec` / UAC) is declined or a relogin is required for the `docker` group. When Docker and the image are already ready, the phone boots immediately without showing the modal. Each row's **`▶ Mở`** button operates independently and always stays clickable while **Stopped** or in **Error**.

### 3.3 Screen Control (`VirtualPhoneScreenWindow` & `Scrcpy`)

Once a device is **Running (`Đang chạy`)**:
- Clicking **Screen (`Màn hình`)** prefers **`scrcpy` 60 FPS** automatically for `RedroidDocker` (`adb://`) when default Scrcpy launch is enabled *(falls back to the built-in PNG window if `scrcpy` is missing)*.
- The row **`⋮`** menu offers both explicitly:
  - **Quick Screen (`Mở màn hình nhanh (Scrcpy)`)**
  - **Control Panel & Telemetry (`Bảng điều khiển & Telemetry (PNG)`)** *(opens `VirtualPhoneScreenWindow`; multiple windows can run in parallel).*
- Inside **`VirtualPhoneScreenWindow`**:
  - **Screen canvas:** click to `Tap`, drag to `Swipe` (auto-maps letterboxed `Stretch="Uniform"` coordinates). Polls every `400ms` for Redroid and `1500ms` for Simulated.
  - **Hardware keys:** `Back`, `Home`, `Recents`, `Vol−`, `Vol+`, `Power`, `Xoay` (Rotate), `Reboot`.
  - **Text bar:** type text and press `Enter` or **Send (`Gửi`)**.
  - **Header bar:** **Open Scrcpy 60 FPS (`Mở Scrcpy (60 FPS)`)** (shown for `adb://`), **Save PNG (`Chụp PNG`)**, and **Side Panel (`Bảng phụ`)** toggle.
  - **Side Panel tabs:**
    - **Telemetry (`Telemetry`):** `CPU`, `RAM`, `Pin` (Battery), `Sóng mạng` (Signal), `Uptime`, resolution, and copyable `Control Endpoint`.
    - **Apps (`Ứng dụng`):** simulated app installer, real **`.apk` installer (`Cài file .apk thật (Redroid)`)** when using `RedroidDocker`, and installed app list (**Uninstall / `Gỡ`** hidden for system apps).
    - **Event Log (`Nhật ký`):** lifecycle, input, RAM tweak, and app install/uninstall history (last 200 entries).
