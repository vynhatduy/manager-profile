# Hướng dẫn Cài đặt & Sử dụng `ManagerProfile`

Tài liệu này hướng dẫn người vận hành cài đặt, thiết lập lần đầu và sử dụng toàn bộ tính năng trên giao diện **ManagerProfile** (0% Web/WebView, Avalonia UI native) đối chiếu trực tiếp với mã nguồn `src/ManagerProfile.Desktop/`.

> **Ngôn ngữ:** [English](../en/USER_GUIDE.md) | **Tiếng Việt**
>
> **Liên kết nhanh:** [README.vi.md](../../README.vi.md) · [Tham chiếu REST API](API_REFERENCE.md) · [Vận hành & Xử lý Sự cố](MAINTENANCE_AND_OPS.md) · [Kiến trúc & Phát triển](ARCHITECTURE_AND_DEV.md)

---

## 1. Yêu cầu Hệ thống & Cài đặt

### 1.1 Yêu cầu cơ bản

- **Hệ điều hành:** Linux x64 (Ubuntu / Linux Mint / Debian có X11 hoặc Wayland) hoặc Windows 10/11 x64. *(Gói macOS `.app`/`.dmg` có script hỗ trợ `scripts/package-macos.sh`, chưa có job CI phát hành mặc định).*
- **Bộ nhớ & Đĩa:** bản thân ứng dụng quản lý chạy nhẹ (native GPU/Skia, mục tiêu `< 80 MB RAM` khi nhàn rỗi). Cần thêm dung lượng trống để lưu gói trình duyệt portable, dữ liệu `user-data-dir` từng hồ sơ, hoặc container Docker Redroid nếu dùng Cloud Phone Android thật.
- **Công cụ tùy chọn cho Cloud Phone Android thật (Linux):** Docker Engine, kernel module `binder`, `adb` và `scrcpy` (cài bằng `sudo apt install -y adb scrcpy`).

### 1.2 Cài đặt & Chạy trên Linux (`linux-x64`)

Tải một trong hai định dạng phát hành (tên file theo `scripts/package-linux.sh`):

1. **Bản `.AppImage` (`ManagerProfile-v<ver>-linux-x64.AppImage`):**
   ```bash
   chmod +x ManagerProfile-v1.0.0-linux-x64.AppImage
   ./ManagerProfile-v1.0.0-linux-x64.AppImage
   ```
   *(Nếu môi trường thiếu FUSE, chạy kèm `APPIMAGE_EXTRACT_AND_RUN=1`.)*

2. **Bản `.tar.gz` (`ManagerProfile-v<ver>-linux-x64.tar.gz`):**
   Bên trong gồm `desktop/`, `node/`, `scripts/build-redroid-arm.sh`, `README.vi.md` và script khởi chạy `run-manager-profile.sh`.
   ```bash
   tar -xzf ManagerProfile-v1.0.0-linux-x64.tar.gz
   cd ManagerProfile-v1.0.0-linux-x64
   ./run-manager-profile.sh
   ```

### 1.3 Cài đặt & Chạy trên Windows (`win-x64`)

1. **Bộ cài `ManagerProfile-v<ver>-win-x64-setup.exe` (Inno Setup):**
   - Chạy file `.exe` (không yêu cầu quyền Administrator vì `PrivilegesRequired=lowest`).
   - Tùy chọn tạo biểu tượng Desktop, hoàn tất cài đặt và mở ứng dụng. Thư mục cài đặt kèm sẵn `node\` chứa `ManagerProfile.Node.exe`.
2. **Bản Portable `ManagerProfile-v<ver>-win-x64-portable.zip`:**
   - Giải nén ra thư mục bạn có quyền ghi, vào thư mục `desktop\` và chạy `ManagerProfile.Desktop.exe`. *(Thư mục `node\` chứa `ManagerProfile.Node.exe`.)*

### 1.4 Thiết lập lần đầu (`First-Run Setup`)

Ngay lần mở đầu tiên (khi chưa có cờ `app.profiles_root_configured = "true"` hoặc thư mục lưu cũ không còn quyền ghi), cửa sổ **`Thiết lập lần đầu — ManagerProfile`** bắt buộc xuất hiện:

1. Ô đường dẫn thư mục lưu Profile (`user-data-dir`) ở chế độ chỉ đọc để tránh gõ sai; nhấn **`Chọn thư mục...`** (hoặc **`Dùng đường dẫn mặc định gợi ý`**).
2. Nhấn **`Xác nhận & Bắt đầu`**. Ứng dụng sẽ tự tạo thư mục nếu chưa tồn tại và ghi thử một tệp tạm (`.mp-write-probe-*`) để xác minh quyền ghi trước khi vào màn hình chính.
3. Nhấn **`Thoát ứng dụng`** sẽ đóng app mà không lưu cấu hình.

### 1.5 Điều hướng thanh bên (Sidebar)

Thanh bên trái (có thể thu gọn/mở rộng bằng nút cạnh phải) gồm 6 mục chức năng thực tế:

- **`Hồ sơ`**: bảng quản lý Antidetect Browser.
- **`Cloud Phone`**: quản lý thiết bị Android / iOS và cửa sổ màn hình điều khiển.
- **`Kho Proxy`**: nhập hàng loạt, kiểm tra Live/GeoIP và gán proxy cho nhóm.
- **`Extensions`**: quản lý tiện ích mở rộng Chromium đã giải nén (`unpacked`).
- **`Automation & Nodes`**: lập lịch Cron định kỳ (`Tác vụ Cron`) và quản lý VPS Linux headless (`Remote Node`).
- **`Cài đặt`**: giao diện Sáng/Tối, cổng Local API, thư mục lưu trữ và Cloud Sync.

Phía dưới thanh bên hiển thị thẻ thống kê nhanh (`Tổng hồ sơ`, `Đang chạy`, `Proxy Live`, `Phones: X/Y`), chấm trạng thái Local API (`API: 127.0.0.1:19995`), và nút chuyển nhanh giao diện **`Nền tối` / `Nền sáng`** *(giao diện mặc định là **Sáng**)*.

---

## 2. Quản lý Antidetect Browser (`Hồ sơ`)

### 2.1 Tạo hồ sơ mới

Từ thanh trên cùng của trang **`Hồ sơ`**, nhấn nút **`Tạo hồ sơ`** để mở menu 3 lựa chọn:

1. **`Tạo hồ sơ tùy chỉnh`**: mở **Right Slide-over Drawer** có thanh neo dọc 5 biểu tượng bên trái:
   - **1. `Cơ bản`:** Tên hồ sơ *(bắt buộc, tối đa 100 ký tự kèm bộ đếm)*, Nhóm (`Group`), Thẻ (`Tags`), Ghi chú (`Remark`), **URL mở sẵn (`Open URL`)** — nhập mỗi dòng 1 URL bắt đầu bằng `http://` hoặc `https://` và nút `+` để chuẩn hóa.
   - **2. `Cookie`:** Dán trực tiếp hoặc **`Nhập file`** / **`Xuất file`** định dạng `JSON (EditThisCookie / Playwright)` hoặc `Netscape (cookies.txt)`; nút **`Dán`** và **`Xóa`**.
   - **3. `Mạng (Direct / Proxy / VPN)`:** Chọn 1 trong 3 chế độ mạng độc lập: `Trực tiếp (Không Proxy/VPN)`, `Proxy` (`Chọn từ Kho Proxy` hoặc `Nhập nhanh Proxy`), hoặc **`VPN (Tùy chọn)`** (chọn cấu hình từ **Kho VPN**, nút **`Kiểm tra kết nối`**, và **`Mở Kho VPN`**). Cạnh tiêu đề có nút **`Tự cấu hình VPN (1 chạm)`** (ưu tiên chọn VPN đang `Live` ít profile dùng nhất, hoặc tự tạo Cloudflare WARP nếu kho trống). Ngay dưới ô chọn VPN có thêm:
     - **`Tạo WARP mới (1 chạm)`**: luôn tạo 1 cấu hình **Cloudflare WARP** mới riêng cho hồ sơ này (tên gợi ý `WARP - <Tên Profile>`, lưu mã hóa `enc:v1:`) và tự gắn ngay vào Profile.
     - **`+ Tạo VPN tại chỗ`**: mở panel gọn để nạp file `.conf`/`.txt`, chèn nhanh 6 mẫu từ **`Chèn cấu hình mẫu`**, hoặc dán WireGuard `.conf` / link `vless://`, `vmess://`, `trojan://`, `ss://`, kèm tùy chọn **`Kiểm tra kết nối (Check Live) ngay sau khi tạo`**. Bấm **`Tạo & gắn vào Profile`** để lưu mã hóa, tự chọn cho hồ sơ và đồng bộ ngay sang tab **`Kho VPN`**.
   - **4. `Tùy chọn & Tài nguyên`:**
     - `Chặn ảnh`, (riêng Brave có `Tắt Brave Shields & Rewards`).
     - Mở rộng **`Cài đặt thêm`**: `Chặn Video / Audio (Media)`, `Chặn Font chữ nặng`, `Tắt tăng tốc GPU`, **`Chế độ tối ưu RAM`**, `Tự động giải phóng RAM định kỳ`, `Chu kỳ xả RAM (giây, 0 = tắt)`, `Mức ưu tiên CPU`, `Giới hạn RAM MB (0 = không giới hạn)`, `URL pattern chặn thêm` (mỗi dòng 1 mẫu, ví dụ `*doubleclick.net*`), và danh sách `Tiện ích mở rộng (Extensions)` đã thêm vào kho.
     - Thẻ **`Đồng bộ dữ liệu`**: bật **`Ghi nhớ ưu tiên đồng bộ Cloud`** để đánh dấu hồ sơ sẵn sàng cho thao tác Cloud Push/Pull.
   - **5. `Fingerprint`:** Chọn 1 trong 5 trình duyệt, Hệ điều hành (`Windows` / `macOS` / `Linux`), nút **`Đổi nhanh`** User Agent, nút **`Ngẫu nhiên Fingerprint`** ở chân drawer, và 4 accordion:
     - `Khu vực & Mạng` (`Timezone`, `Language`, `Chính sách WebRTC`: *Chặn UDP không qua Proxy*, *Chỉ đi qua Proxy*, *Tắt hoàn toàn*, *Mặc định*).
     - `Hiển thị & Đồ họa` (`WebGL Vendor/Renderer`, `Canvas` Noise/Real, `ClientRects` Noise/Real).
     - `Âm thanh & Thiết bị` (`AudioContext` Noise/Real, `Fingerprint Seed`).
     - `Phần cứng & Nâng cao` (`Số nhân CPU (Cores)`, `RAM thiết bị (GB)`).
   - Góc trên Drawer có nút **`Tự cấu hình nhanh`**: tự đặt tên (nếu trống), chọn trình duyệt tối ưu, cân bằng Proxy Live ít dùng nhất và sinh Fingerprint nhất quán.

2. **`Tạo nhanh ngẫu nhiên 1 chạm`**: tạo ngay 1 hồ sơ với tên UUID v4, chọn engine tốt nhất hiện có và sinh fingerprint nhất quán.

3. **`Tạo nhanh hàng loạt (1–50)`** (`QuickAutoProfileDialog`): chọn **`Số lượng (1–50)`**, `Tiền tố tên` *(để trống = UUID)*, `Nhóm (Group)`, `Trình duyệt`, `Chế độ gán Proxy` (tự động cân bằng Proxy Live ít hồ sơ dùng nhất).

### 2.2 Năm loại trình duyệt & Tự động tải lõi khi bấm `Mở`

| Nhãn trên UI | Enum `BrowserEngineType` | Đặc điểm |
| :--- | :--- | :--- |
| **`Core nhẹ`** | `PortableChromium` | Nhân `ungoogled-chromium` / `fingerprint-chromium` (`148.0.7778.215`) hỗ trợ cờ C++ `--fingerprint*` (Brand, Platform, GPU Vendor/Renderer, Canvas/Audio/ClientRects noise, CPU, RAM). |
| **`Chrome`** | `Chrome` | Google Chrome. |
| **`Edge`** | `Edge` | Microsoft Edge. |
| **`Brave`** | `Brave` | Brave Browser (mặc định tắt Shields & Rewards để hạn chế can thiệp script tự động). |
| **`Cốc Cốc`** | `CocCoc` | Cốc Cốc Browser. |

- **Cơ chế tải lười (Lazy Download):** Khi tạo hồ sơ, ứng dụng **không** ép tải ngay. Nếu máy chưa có trình duyệt tương ứng, dòng hồ sơ hiện badge **`Chưa tải gói <Engine>`**. Ở lần bấm **`Mở`** đầu tiên, cửa sổ **`Đang mở trình duyệt...`** (`DependencyDownloadDialog`) tự động hiển thị tiến trình: kiểm tra → tải xuống (`XX% — MB / tổng MB`) → xác minh SHA-256 → giải nén → đăng ký → khởi chạy. Có thể nhấn nút `X` để hủy sạch tệp tạm.
- **Lưu ý theo hệ điều hành:**
  - **Linux (`linux-x64`):** cả 5 engine đều có gói portable (`.zip`, `.tar.xz`, `.deb`) tự tải và giải nén vào `cores/`.
  - **Windows / macOS:** `Core nhẹ` tải bản portable (`win-x64` `.zip` / `osx-arm64` `.dmg`). Với 4 trình duyệt hệ thống (`Chrome`, `Edge`, `Brave`, `Cốc Cốc`), app tải bộ cài chính hãng về `downloads/browsers/` và hướng dẫn bạn hoàn tất cài đặt thủ công (không chạy cài ngầm).

### 2.3 Tối ưu RAM & Chủ động giải phóng RAM

Trong `ProfileEditorDialog` → mục **`Tùy chọn & Tài nguyên`** → mở **`Cài đặt thêm`** → **`Chế độ tối ưu RAM`**:

| Chế độ trên UI | Enum | Hành vi thực tế khi khởi chạy Chromium | Chu kỳ xả RAM mặc định |
| :--- | :--- | :--- | :--- |
| **`Tiêu chuẩn`** | `Standard` | Không ép `--renderer-process-limit` hay `--js-flags` (trừ khi đặt `Giới hạn RAM MB`). | `0` (tắt) |
| **`Cân bằng (Khuyên dùng)`** | `Balanced` *(mặc định)* | `--js-flags=--max-old-space-size=384 --optimize-for-size`, `--process-per-site`, `--renderer-process-limit=2`, cache đĩa 32 MB / media 16 MB, `--enable-features=HighEfficiencyModeAvailable`. | `90 giây` |
| **`Siêu tiết kiệm`** | `UltraLowRam` | `--js-flags=--max-old-space-size=256 --optimize-for-size`, `--process-per-site`, `--renderer-process-limit=1`, `--disable-site-isolation-trials`, cache đĩa 20 MB / media 10 MB, `--disable-extensions-file-access-check`, tự gắn `--disable-extensions` nếu không chọn extension. | `45 giây` |

- **Tự động xả RAM định kỳ:** gửi CDP `Memory.forciblyPurgeJavaScriptMemory` (fallback `HeapProfiler.collectGarbage`) tới các tab đang mở; riêng trên Windows gọi thêm `EmptyWorkingSet` cho toàn bộ Job Object.
- **Giải phóng RAM thủ công:** khi profile đang chạy, bấm menu **`⋮`** → **`Giải phóng RAM ngay`** (hoặc tick nhiều dòng và bấm nút **`Giải phóng RAM ngay`** trên thanh thao tác hàng loạt phía dưới).
- Trên bảng hồ sơ, cột **`Hệ thống`** hiển thị RAM realtime (trên Linux đo bằng `Pss:` từ `smaps_rollup` để không cộng trùng bộ nhớ chia sẻ). Nếu vượt `Giới hạn RAM MB`, biểu tượng cảnh báo vàng sẽ xuất hiện.

### 2.4 Quản lý Kho Proxy & Kho VPN (`Kho Proxy & VPN`)

Màn hình gồm 2 tab gọn gàng: **`Kho Proxy`** và **`Kho VPN`**.

#### Tab `Kho VPN` (tùy chọn theo từng Profile — lõi `sing-box` userspace)
- **Không dùng TUN toàn hệ thống, không cần quyền Root/Admin:** Mỗi profile dùng VPN khởi chạy 1 tiến trình `sing-box` riêng (`v1.11.15`), mở inbound `mixed` cục bộ `127.0.0.1:<port>` và truyền vào Chromium qua `--proxy-server`. Nhiều profile có thể chạy song song nhiều IP VPN/Proxy/Direct khác nhau.
- **Nhập cấu hình & Mẫu chuẩn:** Bấm **`+ Thêm VPN`** để chọn file **WireGuard `.conf`** (**`Chọn file .conf...`**), dùng dropdown **`Chèn cấu hình mẫu`** (6 mẫu chuẩn: WireGuard, VLESS Reality, VLESS WS+TLS, VMess WS+TLS, Trojan TLS, Shadowsocks SIP002), hoặc dán trực tiếp nội dung `.conf` / nhiều dòng link **`vless://`**, **`vmess://`**, **`trojan://`**, **`ss://`**.
- **Tạo nhanh 1 chạm (Cloudflare WARP):** Bấm **`Tạo nhanh 1 chạm (Cloudflare WARP)`** ngay trên thanh công cụ để sinh cặp khóa X25519 thuần C#, đăng ký thiết bị WARP và lưu trực tiếp WireGuard `.conf` (mã hóa `enc:v1:`) vào Kho VPN.
- **Nhà cung cấp & Đồng bộ (`Nhà cung cấp & Đồng bộ`):** Mở panel quản lý để thêm **Subscription URL** (tự giải mã cả Base64 lẫn plaintext nhiều dòng URI, chống trùng khi đồng bộ lại), **Mullvad** (nhập Account Number để đồng bộ WireGuard relay), hoặc **Cloudflare WARP** (tùy chọn WARP+ License Key), bấm **`Đồng bộ ngay`**, hoặc dùng khu vực **`Nhập ProtonVPN (.conf / .zip)`** (kèm chống Zip-Slip và nút mở trang tải cấu hình ProtonVPN).
- **Bảo mật:** `RawConfigOrUri`, `SubscriptionUrl`, và `ApiKeyOrToken` được mã hóa qua `ISecretProtector` (`enc:v1:`) trong SQLite; file JSON cấu hình tạm của `sing-box` đặt quyền `chmod 600` (POSIX) và tự xóa ngay khi dừng tunnel hoặc thoát app.
- **Kiểm tra & Kill-Switch:** Hỗ trợ **`Check Live`** từng dòng hoặc **`Check Live hàng loạt`**. Khi `proxy.kill_switch_enabled` đang bật, nếu VPN không khả dụng lúc mở hồ sơ, app tự chặn mở trình duyệt để bảo vệ IP thật.
- **Tải lười `sing-box`:** Lần đầu mở hồ sơ dùng VPN mà máy chưa có binary `sing-box` (kiểm tra theo `vpn.singbox_binary_path` → `<cores_dir>/vpn/sing-box/` → `$PATH`), app tự hiện hộp thoại tiến độ tải và giải nén an toàn.

#### Tab `Kho Proxy`

- **Định dạng nhập hàng loạt** (mỗi dòng 1 proxy; bỏ qua dòng trống và dòng bắt đầu bằng `#`):
  - `IP:Port` *(mặc định HTTP)*
  - `IP:Port:Tài khoản:Mật khẩu` *(mặc định HTTP)*
  - `http://ip:port:user:pass`, `https://ip:port:user:pass`, `socks5://ip:port:user:pass`
  - `http://user:pass@ip:port`, `https://user:pass@ip:port`, `socks5://user:pass@ip:port`
  - Hỗ trợ IPv6 dạng `[host]:port`.
- **Thao tác:**
  - **`Nhập Proxy`**: parse, báo lỗi chi tiết từng dòng sai nếu có, và thêm các dòng hợp lệ vào kho.
  - **`Kiểm tra tất cả`** / **`Kiểm tra proxy đã chọn`**: kiểm tra live/dead, đo độ trễ (`ms`) và lấy GeoIP (Quốc gia / Múi giờ).
  - **`Gán vào nhóm`**: chọn `Nhóm đích` và chế độ phân phối rồi gán hàng loạt proxy đã chọn cho các hồ sơ trong nhóm.
  - **`Link đổi IP (Rotate URL)` & nút `Đổi IP`**: chọn một dòng proxy trong bảng, nhập URL đổi IP (`http://` hoặc `https://`) và nhấn **`Lưu Link đổi IP`**. Nút **`Đổi IP`** trên dòng (và mục **`Đổi IP Proxy`** trong menu **`⋮`** của hồ sơ đang gắn proxy đó) sẽ gọi đổi IP, tự động kiểm tra lại Live/GeoIP (`IP thoát`, `Quốc gia / Múi giờ`, `Độ trễ`) và đồng bộ vào SQLite.
  - **`Xóa đã chọn`**.
- **An toàn Proxy (Kill-Switch Fail-Closed):** Mặc định bật trong **`Cài đặt` → `Proxy Kill-Switch`**. Khi mở hồ sơ có gắn Proxy, nếu proxy chết, timeout (8s) hoặc sai xác thực, app **chặn không mở trình duyệt** để tránh lộ IP thật.
- **Lưu ý:** Khi mở trình duyệt gắn proxy có xác thực (`user:pass`) hoặc `socks5://`, `LocalProxyBridge` tự xác thực ngầm qua loopback cục bộ nên trình duyệt **không bao giờ hiện popup hỏi mật khẩu**.

### 2.5 Quản lý `Extensions`

1. Mở trang **`Extensions`** trên thanh bên.
2. Nhấn **`Chọn thư mục...`** và chọn thư mục extension đã giải nén *(có chứa tệp `manifest.json`)*.
3. Có thể nhập `Tên tùy chỉnh (không bắt buộc)` và tick **`Bật mặc định`**.
4. Nhấn **`Thêm Extension`**. Sau đó vào `ProfileEditorDialog` → `Tùy chọn & Tài nguyên` → `Cài đặt thêm` → `Tiện ích mở rộng (Extensions)` để tick gắn cho từng profile.

### 2.6 Thao tác nâng cao

- **Sắp xếp cửa sổ (Window Tiling):** Trên thanh công cụ trang **`Hồ sơ`**, nhấn biểu tượng lưới để chọn:
  - `Tự động chia lưới (Auto Grid)`
  - `Lưới tùy chỉnh (N × M)`
  - `Xếp tầng (Cascade)`
- **Đồng bộ thao tác cửa sổ (Window Synchronizer):** Nhấn biểu tượng liên kết cạnh nút xếp cửa sổ để mở hộp thoại **`Đồng bộ cửa sổ`**: chọn **`Cửa sổ chính (Master)`**, tick các **`Cửa sổ phụ (Slave)`**, chọn sự kiện (`Nhấp chuột`, `Di chuyển chuột`, `Cuộn`, `Bàn phím`), chỉnh **`Jitter tối thiểu/tối đa (ms)`** (0–5000 ms) rồi bắt đầu đồng bộ.
  > **Lưu ý nền tảng:** Hỗ trợ native đầy đủ trên **Windows** (Win32 hooks), **Linux X11** (`libX11`/`libXtst` — phiên **Wayland** thuần hoặc thiếu `DISPLAY` sẽ hiển thị cảnh báo tiếng Việt hướng dẫn chuyển sang Xorg/X11) và **macOS** (`CoreGraphics CGEventTap` — cần bật quyền trong *System Settings → Privacy & Security → Accessibility*).
- **Cloud Sync (đa máy S3 / Cloudflare R2 / MinIO / SFTP):**
  1. Vào **`Cài đặt`** → bật **`Cloud Sync (S3 / Cloudflare R2 / SFTP)`**.
  2. Chọn `Nhà cung cấp` (`S3 / Cloudflare R2 / MinIO` hoặc `SFTP / VPS`), kiểm tra `ID máy`, `Thời gian giữ khóa (giây)` (30–86400s), điền thông tin kết nối. Có thể bật thêm **`Mã hóa đầu-cuối (E2E AES-256-GCM)`** và nhập `Passphrase E2E` để mã hóa gói nén ngay trên máy trước khi upload (mặc định tắt để tương thích bản sao lưu cũ). Bấm **`Kiểm tra kết nối`** → **`Lưu cài đặt`**.
  3. Tại trang **`Hồ sơ`**, dùng menu **`⋮`** (`Cloud Push`, `Cloud Pull`) hoặc menu **`Thêm`** (`Cloud Push đã chọn`, `Cloud Pull đã chọn`, `Mở khóa Cloud đã chọn` khi máy khác bị treo khóa). Profile phải đang **Dừng** trước khi Push/Pull.
- **Bảo mật Local REST API (`X-API-Key`):** Trong **`Cài đặt` → `Chung & Local API (REST)`**, bạn có thể bật/tắt **`Yêu cầu xác thực X-API-Key`**, **Ẩn/Hiện**, **`Tạo khóa`** ngẫu nhiên 256-bit và **`Sao chép`**. Thay đổi có hiệu lực ngay sau khi nhấn **`Lưu cài đặt`**.
- **Thùng rác & Khôi phục (`Thùng rác (N)`):**
  - Khi bấm **`Xóa`** (hoặc **`Chuyển vào Thùng rác`** trong menu **`⋮`**), hồ sơ được chuyển sang tab **`Thùng rác (N)`** và **giữ nguyên thư mục `user-data-dir`** (Cookie/phiên đăng nhập).
  - Trong tab **`Thùng rác (N)`**, có thể bấm **`Khôi phục`**, **`Xóa vĩnh viễn`** trên từng dòng, hoặc **`Dọn sạch Thùng rác`** (có xác nhận).
  - Thời gian tự động giữ trong Thùng rác chỉnh tại **`Cài đặt` → `Thùng rác & Bảo trì bộ nhớ đệm`** (`trash.retention_days`, mặc định `30` ngày, `0` = tắt tự động dọn).
- **Nhập / Xuất Profile hàng loạt (`CSV` & `JSON`):**
  - Trong menu **`+ Tạo hồ sơ ▾`** hoặc **`Thêm ▾`** → **`Nhập CSV / JSON...`**. Parser CSV chuẩn RFC 4180 tương thích file từ GPM Login / BitBrowser / AdsPower (chấp nhận tên cột linh hoạt như `profile_name`, `browser`, `open_url`, `note`, `cookie`/`cookies`), tự tạo `Group`, `Tag`, `ProxyServer` mới và nạp luôn Cookie nếu có.
  - Xuất danh sách đã chọn (hoặc toàn bộ hồ sơ đang hoạt động) qua menu **`Thêm ▾`** hoặc **`Xuất ▾`** trên thanh hành động hàng loạt: **`Xuất JSON (kèm Cookie)...`**, **`Xuất JSON...`**, **`Xuất CSV...`**.
- **Dọn rác Cache 1 chạm:**
  - Dùng mục **`Dọn Cache`** trong menu **`⋮`** của từng hồ sơ đang dừng, nút **`Dọn Cache`** trên thanh hành động hàng loạt, hoặc **`Dọn Cache toàn hệ thống`** trong **`Cài đặt`**. Chỉ xóa cache nặng (`Cache`, `Code Cache`, `GPUCache`, `GrShaderCache`, `DawnCache`, `ShaderCache`, `Crashpad`, `Service Worker/CacheStorage`...), bỏ qua hồ sơ đang chạy và giữ nguyên 100% Cookie/Local Storage/IndexedDB/Login Data/Bookmarks/Preferences/Extensions.
- **Gắn Proxy tự động:**
  - Trên thanh hành động hàng loạt của trang **`Hồ sơ`** (`Gắn Proxy tự động ▾`) hoặc trong trang **`Kho Proxy`** (`Gắn Proxy tự động`), chọn chiến lược **`Chưa dùng (1-1)`** hoặc **`Cân bằng ít dùng nhất`** (chỉ chọn Proxy đang `Hoạt động`).
- **Thao tác Cookie nhanh (không cần mở trình duyệt):**
  - Menu **`⋮`** của từng hồ sơ dừng có **`Nhập Cookie...`** và **`Xuất Cookie...`** (hỗ trợ cả JSON và Netscape `cookies.txt`).
  - Thanh hành động hàng loạt → **`Xuất ▾` → `Xuất Cookie hàng loạt...`** cho phép chọn thư mục đích và xuất mỗi hồ sơ thành `<safe_name>_<shortId>.json`.
- **`Automation & Nodes`:**
  - Tab **`Tác vụ Cron`**: bấm **`Tạo Job mới`**, đặt `Tên job`, biểu thức `Cron` 5 trường (ví dụ `*/30 * * * *`), `Nhóm đích`, `Tệp thực thi / Trình thông dịch` (`python3`, `node`...), `Tham số`, `Thư mục làm việc`, `Thời gian chờ tối đa (giây)` (5–86400s). Khi chạy, tiến trình nhận 3 biến môi trường: `MANAGER_PROFILE_API_URL`, `MANAGER_PROFILE_IDS`, `MANAGER_PROFILE_GROUP_ID`. Xem kết quả tại bảng `Nhật ký thực thi` hoặc chạy thử bằng **`Chạy ngay`**.
  - Tab **`Remote Node`**: bấm **`Thêm Node mới`**, nhập `Tên Node`, `URL gốc` (`http://<ip-vps>:19995`), `X-API-Key`, rồi bấm **`Kiểm tra kết nối`**, **`Tải danh sách hồ sơ`**, và điều khiển **`Bắt đầu`** / **`Dừng`** (tùy chọn **`Chạy headless (không giao diện)`**).
  - Tab **`Chạy hàng loạt`**: chọn nhiều hồ sơ (hoặc **`Chọn hết`**), chọn script (`python3`/`node`/`/bin/sh`), chỉnh **`Số luồng đồng thời (1–20)`**, **`Timeout / hồ sơ (giây)`**, tùy chọn **`Tự mở & đóng trình duyệt`** (luôn gọi `StopAsync` trong `finally` kể cả khi lỗi/timeout), dùng các biến môi trường `MP_PROFILE_ID`, `MP_PROFILE_NAME`, `MP_API_URL`, `MP_API_KEY`, `MP_DEBUG_PORT`, `MP_WS_ENDPOINT` hoặc placeholder `{profile_id}`, `{ws_endpoint}`, `{debug_port}`. Theo dõi trực tiếp tiến độ từng hồ sơ và **Nhật ký thời gian thực** (lọc theo hồ sơ, **`Sao chép log`**, **`Xóa log`**), hoặc bấm **`Dừng tất cả`**.
- **Cập nhật ứng dụng tự động (Banner thông báo & `Cài đặt` → `Cập nhật ứng dụng`):**
  - Khi khởi động ứng dụng (nếu bật **`Tự động kiểm tra bản cập nhật khi khởi động`**), ứng dụng chờ vài giây rồi kiểm tra nền GitHub Releases (`timeout 15s`, không làm chậm khởi động nếu mất mạng). Có thể bật thêm **`Bao gồm bản thử nghiệm (pre-release)`** hoặc tùy chỉnh **`Nguồn cập nhật (Feed URL)`**.
  - Khi có phiên bản mới chưa bị bỏ qua, thanh **Banner cập nhật** sẽ xuất hiện gọn phía trên nội dung với 3 nút: **`Tải & Cập nhật`**, **`Bỏ qua bản này`** và **`Đóng`**. Bấm **`Tải & Cập nhật`** sẽ tải ngay ở nền (không ép chuyển tab) và bật **thanh tiến trình cập nhật cố định dưới cùng `MainWindow`** xuyên suốt mọi tab (`% • MB • MB/s`, indeterminate khi xác minh SHA-256 kèm khóa nút **`Hủy tải`**).
  - Khi tải & xác minh xong (`Stage = Ready`), thanh dưới cùng tự động hiện nút nổi bật **`Khởi động lại & Cập nhật`** (kèm **`Để sau`** để ẩn thanh mà vẫn giữ trạng thái sẵn sàng trong **`Cài đặt`**); nếu lỗi hoặc đã hủy sẽ hiện lý do tiếng Việt kèm **`Thử lại`** và **`Đóng`**.
  - Trong **`Cài đặt`** (bố cục **1 cột toàn chiều ngang** kèm **thanh menu con ngang** gồm 5 tab: **`Chung`**, **`Cloud Sync`**, **`Bảo trì`**, **`Cập nhật`**, **`Chẩn đoán`** và thanh nút **`Lưu cài đặt`** cố định phía dưới), mục **`Cập nhật ứng dụng`** dùng chung một nguồn trạng thái với thanh dưới cùng, hiển thị phiên bản hiện tại động (đồng bộ ở cả đầu Sidebar, thanh trạng thái đáy `MainWindow` và card `Cập nhật ứng dụng`), lần kiểm tra gần nhất, ngày phát hành, dung lượng gói, khung **`Ghi chú phát hành (Release Notes)`** mở rộng chiều cao cuộn được, toggle **`Tự động khởi động lại để áp dụng ngay sau khi tải xong`** (`update.auto_apply_after_download`, mặc định `true` — vẫn hỏi xác nhận nếu còn phiên đang chạy), **`Tải bản cập nhật`** (tự ẩn khi đã tải xong), **`Hủy tải`**, **`Mở thư mục tải về`**, **`Bỏ qua phiên bản này`**, và **`Khởi động lại & Cập nhật`** (nút pill góc dưới Sidebar tự mở thẳng tab **`Cập nhật`** khi có bản mới, và đổi sang **`Khởi động lại vX.Y.Z`** khi đã tải xong):
    - *Linux `.AppImage`*: tự cấp `chmod +x`, sinh script detached `apply-update.sh` (ghi log `apply-update.log`), đợi tiến trình thoát, sao lưu bản cũ thành `.bak`, thay thế và khởi chạy lại mà không chạm `profiles/`, `phones/`, `manager_profile.db`, `.secret.key`.
    - *Windows `setup.exe`*: khởi chạy bộ cài đặt và đóng sạch ứng dụng để nâng cấp.
    - *Linux `.tar.gz` / Windows `portable.zip`*: giải nén an toàn vào `staging/`; nếu thư mục ứng dụng có quyền ghi (hỗ trợ cả cấu trúc lồng `desktop/` + `node/` lẫn cấu trúc phẳng), tự sinh script detached (`apply-update.sh` / `apply-update.cmd`, ghi log `apply-update.log`) chép đè an toàn (loại trừ `profiles/`, `phones/`, `updates/`, `database.db*`, `manager_profile.db*`, `.secret.key`) và tự khởi động lại bản mới; chỉ fallback thủ công khi thư mục cài đặt chỉ có quyền đọc.
    - Nếu đang có hồ sơ trình duyệt hoặc Cloud Phone chạy, ứng dụng sẽ hiện cảnh báo xác nhận và dừng sạch toàn bộ phiên trước khi khởi động lại.
- **Chẩn đoán hệ thống (`Cài đặt` → `Chẩn đoán hệ thống`):**
  - Bấm **`Làm mới báo cáo`** để xem phiên bản, OS/Arch, trạng thái Local API, dung lượng đĩa trống và log `CrashLogger`; **`Quét & Dọn khóa SingletonLock`** để dọn khóa treo chỉ trên các hồ sơ đang dừng; **`Sao chép báo cáo`** hoặc **`Xóa log cũ`**.

---

## 3. Quản lý Box Cloud Phone (`Cloud Phone`)

### 3.1 Phân biệt nhà cung cấp (`Nhà cung cấp (Providers)`)

Nhấn nút **`Nhà cung cấp (Providers)`** trên trang **`Cloud Phone`** để xem trạng thái và bấm **`Kiểm tra kết nối`**:

| Nhà cung cấp | Trạng thái | Hỗ trợ OS | Ghi chú sử dụng |
| :--- | :--- | :--- | :--- |
| **`Simulated (Giả lập cục bộ)`** | **`Sẵn sàng`** | Android & iOS | Giả lập cục bộ lưu tại `phones/<id>/state.json`, vẽ PNG bằng `PurePngRenderer`, không cần Docker hay phần cứng. |
| **`Android Docker (Redroid)`** | **`Sẵn sàng`** | Chỉ Android | Chạy Android container thật qua Docker (cần Linux có kernel `binder`, tùy chọn `/dev/dri` tăng tốc GPU và `scrcpy`). Chỉnh nhanh ngay trong modal: `ImageName`, `GpuMode` (`auto`/`host`/`guest`), `Scrcpy FPS` (15–120), `Bitrate (-b)`, `Mở màn hình bằng Scrcpy mặc định`, và `Chế độ độ phân giải nhẹ (720×1280 @ 320dpi)`. |
| `Local ADB Box (Giai đoạn 2)` | `Giai đoạn 2` | Android | Slot mở rộng cho box điện thoại ADB vật lý. |
| `Local iOS Box (Giai đoạn 2)` | `Giai đoạn 2` | iOS | Slot mở rộng cho thiết bị iOS thật. |
| `Cloud Phone API (Giai đoạn 2)` | `Giai đoạn 2` | Android & iOS | Slot mở rộng cho dịch vụ Cloud Phone bên thứ ba. |
| `Custom HTTP Provider (Giai đoạn 2)` | `Giai đoạn 2` | Android & iOS | Slot mở rộng cho backend HTTP tùy biến. |

### 3.2 Tạo thiết bị Cloud Phone

Nhấn nút **`Tạo Phone`** để chọn:
- **`Tạo nhanh Android (1 chạm)`**: ưu tiên `Android Docker (Redroid)` nếu đang bật (fallback `Simulated` nếu tắt).
- **`Tạo nhanh iOS (1 chạm)`**: luôn tạo bằng `Simulated`.
- **`Tạo tùy chỉnh (Drawer)`** (`PhoneEditorDrawer`) gồm **5 mục**:
  1. **`1. Thông tin cơ bản`**: Tên *(tự sinh UUID v4 nếu để trống)*, Hệ điều hành (`Android` / `iOS` — cố định sau khi tạo), `Nhà cung cấp`, `Nhóm`, `Thẻ (Tags)`, `Ghi chú`.
  2. **`2. Mạng (Trực tiếp / Proxy / VPN)`**:
     - Chọn **`Trực tiếp`**, **`Proxy`** (từ Kho Proxy), hoặc **`VPN`** (từ **Kho VPN** dùng chung, chạy `sing-box` userspace qua bridge `docker0` / `host.docker.internal` cho container Redroid).
     - Khi chọn **`VPN`**: hỗ trợ nút **`Tự cấu hình VPN (1 chạm)`** (chọn VPN Live ít dùng nhất hoặc tự tạo Cloudflare WARP), **`Tạo WARP mới (1 chạm)`**, **`Kiểm tra`**, và **`Mở Kho VPN`**.
     - **Kill-Switch (Fail-Closed):** nếu VPN lỗi hoặc chết, hệ thống chặn mở Cloud Phone và báo lỗi tiếng Việt rõ ràng để bảo vệ IP thật; khi dừng thiết bị hoặc thoát app, tiến trình `sing-box` được dọn sạch tự động.
     - Mục **`Tùy chỉnh nâng cao (SIM mô phỏng & GPS)`** (thu gọn mặc định): chứa nút bật/tắt **`Bật mô phỏng SIM (Nâng cao)`** (mặc định **Tắt** để không ép các thuộc tính `gsm.sim.operator.*` khi dùng VPN/Proxy sạch) cùng `Nhà mạng`, `MCC`, `MNC`, `Vĩ độ/Kinh độ GPS`.
  3. **`3. Cấu hình phần cứng & phần mềm`**: chọn `Model thiết bị mẫu` (10 mẫu Android, 6 mẫu iOS), `Seed`, nút **`Random cấu hình`**, và expander **`Thông số chuyên sâu (tách biệt Android / iOS)`**:
     - Android: `IMEI` (kiểm tra thuật toán Luhn 15 số), `Android ID`, `Serial Number`, `Security Patch`, `Build Fingerprint`.
     - iOS: `Model Identifier`, `iOS Serial Number`, `UDID`, `IDFA`, `IDFV`.
  4. **`4. Mức độ tiết kiệm RAM (Android / Redroid)`**:
     - **`Tiêu chuẩn`** (`Standard`): giữ độ phân giải gốc / override, không gắn giới hạn `--memory`.
     - **`Cân bằng (Khuyên dùng)`** (`Balanced` — mặc định): tối đa `720×1280 @ 320dpi`, `heapgrowthlimit=192m`, `heapsize=384m`, `--memory=1536m`, tắt 3 animation scale sau boot.
     - **`Siêu tiết kiệm`** (`UltraLowRam`): `540×960 @ 240dpi`, `ro.config.low_ram=true`, `heapgrowthlimit=128m`, `heapsize=256m`, `--memory=1152m`, tắt 3 animation scale sau boot.
  5. **`5. Ứng dụng cài lần đầu` (Bootstrap Apps):**
     Danh mục mặc định gồm **11 ứng dụng**, phân rõ trạng thái bằng badge:
     - **`Tải trực tiếp`** (mặc định có URL thật): `Cromite (Chromium x86_64)`, `F-Droid`, `Aurora Store`, `APKPure`, `Telegram`.
     - **`Cần .apk cục bộ`** (không có link trực tiếp cố định): `Google Chrome`, `Facebook` *(ARM)*, `TikTok` *(ARM)*, `Instagram` *(ARM)*, `Shopee` *(ARM)*, `Zalo` *(ARM)*.
     - **`Có sẵn trong kho`**: tự phát hiện nếu bạn đã chép file `.apk`/`.xapk`/`.apkm` vào `<profiles_root>/downloads/apks/<packageId>/`.
     - Nút nhanh: **`Mở kho APK`** (mở thư mục kho chung trên máy), **`Bộ cơ bản`** (tự tick `Cromite + Aurora Store + F-Droid`), **`Bỏ chọn hết`**, và nút **`Chọn .apk`** trên từng dòng (hỗ trợ `*.apk`, `*.xapk`, `*.apkm`).
     - Các app có badge vàng **`ARM`** yêu cầu `libndk_translation` khi chạy trên Redroid x86_64 (xem hướng dẫn dựng image trong [MAINTENANCE_AND_OPS.md](MAINTENANCE_AND_OPS.md)).

> **Lưu ý khi khởi động có lỗi cài app lần đầu:** Thiết bị vẫn vào trạng thái **`Đang chạy`** (không bị hủy). Trên đầu bảng sẽ xuất hiện **banner cảnh báo** kèm nguyên nhân tiếng Việt chi tiết và nút **`Thử cài lại app chưa xong`**.

> **Tự động thiết lập môi trường cho `Android Docker (Redroid)`:** Khi bấm **`▶ Mở`** lần đầu (hoặc khi Docker daemon dừng, thiếu kernel module `binder` trên Linux hay chưa có image Redroid), ứng dụng sẽ tự mở hộp thoại tiến trình **4 bước** (`1. Kiểm tra Docker` → `2. Thiết lập môi trường` → `3. Tải hệ điều hành Android` → `4. Khởi chạy máy`) kèm thanh `%`/dung lượng trực tiếp, nút **`Hủy`** an toàn và nút **`Thử lại`** nếu bạn từ chối hộp thoại cấp quyền (`pkexec` / UAC) hoặc cần đăng xuất để nhận nhóm `docker`. Khi môi trường và image đã sẵn sàng, máy sẽ khởi chạy nhanh không hiện modal. Nút **`▶ Mở`** của từng dòng hoạt động độc lập và luôn bấm lại được khi máy ở trạng thái **`Đã dừng`** hoặc **`Lỗi`**.

### 3.3 Điều khiển màn hình (`VirtualPhoneScreenWindow` & `Scrcpy`)

Sau khi nhấn **`Mở`** và máy chuyển sang **`Đang chạy`**:
- Nút **`Màn hình`** tự động ưu tiên mở **`scrcpy` 60 FPS** nếu là máy `RedroidDocker` (`adb://`) và đang bật `Mở màn hình bằng Scrcpy mặc định` *(tự fallback về cửa sổ nội bộ nếu máy chưa cài `scrcpy`)*.
- Menu **`⋮`** trên từng dòng có 2 lựa chọn tách biệt:
  - **`Mở màn hình nhanh (Scrcpy)`**
  - **`Bảng điều khiển & Telemetry (PNG)`** *(mở `VirtualPhoneScreenWindow`, hỗ trợ mở song song nhiều cửa sổ).*
- Trong cửa sổ **`VirtualPhoneScreenWindow`**:
  - **Vùng màn hình:** click để `Tap`, nhấn giữ kéo thả để `Swipe` (tự quy đổi tọa độ letterbox `Stretch="Uniform"`). Redroid làm mới ảnh mỗi `400ms`, Simulated mỗi `1500ms`.
  - **Dải nút cứng:** `Back`, `Home`, `Recents`, `Vol−`, `Vol+`, `Power`, `Xoay`, `Reboot`.
  - **Thanh nhập chữ:** gõ văn bản rồi nhấn `Enter` hoặc **`Gửi`**.
  - **Tiêu đề trên cùng:** nút **`Mở Scrcpy (60 FPS)`** (chỉ hiện với `adb://`), **`Chụp PNG`** (lưu ảnh màn hình ra máy), **`Bảng phụ`** (ẩn/hiện panel bên phải).
  - **Bảng phụ gồm 3 tab:**
    - **`Telemetry`**: `CPU`, `RAM`, `Pin`, `Sóng mạng`, `Uptime`, `Độ phân giải`, và `Control Endpoint` (có nút sao chép).
    - **`Ứng dụng`**: form `Cài ứng dụng giả lập`, thêm khu vực **`Cài file .apk thật (Redroid)`** (`Chọn file .apk...` → **`Cài đặt APK`**) khi dùng `RedroidDocker`, và danh sách ứng dụng đã cài (nút **`Gỡ`** ẩn với ứng dụng hệ thống).
    - **`Nhật ký`**: lịch sử vòng đời, thao tác input, RAM tweak và cài/gỡ app (tối đa 200 mục gần nhất).
