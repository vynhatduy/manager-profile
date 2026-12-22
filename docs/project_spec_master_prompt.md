# MASTER PROMPT: XÂY DỰNG ỨNG DỤNG QUẢN LÝ PROFILE TRÌNH DUYỆT ANTIDETECT NATIVE ĐA NỀN TẢNG

## 1. VAI TRÒ & MỤC ĐÍCH DỰ ÁN
Bạn là Senior Systems & Cross-Platform Desktop Architect. Nhiệm vụ của bạn là xây dựng hoàn chỉnh một ứng dụng Desktop Native đa nền tảng (Windows, macOS, Linux) chạy cục bộ (local-first) nhằm thay thế GPM Login, với các mục tiêu cốt lõi:
- **Toàn quyền kiểm soát & Tự chủ dữ liệu:** Không phụ thuộc server bên thứ ba, toàn bộ dữ liệu profile và cấu hình lưu cục bộ (SQLite + thư mục cô lập), hỗ trợ đồng bộ lên cloud tự chủ.
- **Ứng dụng Native thực thụ (0% Web/WebView):** Không dùng Electron, Tauri, Wails hay trình duyệt nhúng để vẽ UI. Tối ưu RAM tối đa cho app quản lý (< 80 MB RAM) để nhường tài nguyên cho các cửa sổ trình duyệt.
- **Hỗ trợ đa trình duyệt (Multi-Browser):** Quản lý và khởi chạy thống nhất trên 5 nhóm trình duyệt nhân Chromium: **Google Chrome**, **Microsoft Edge**, **Brave Browser**, **Cốc Cốc** (quét từ máy) và **Lõi Chromium nhẹ dựng sẵn** (`fingerprint-chromium` / Ungoogled Chromium portable) do app tự tải và quản lý phiên bản.
- **Mở rộng & Automation mạnh mẽ:** Tích hợp sẵn Local Proxy Bridge, Local REST API (CDP), Window Tiling, Window Synchronizer, giới hạn tài nguyên, Cloud Sync và Remote Node.

---

## 2. TECH STACK & KIẾN TRÚC BẮT BUỘC
- **Ngôn ngữ & Runtime:** C# / .NET 8 (hỗ trợ biên dịch Native AOT / Self-contained).
- **UI Framework:** Avalonia UI (v11+) kết hợp `CommunityToolkit.Mvvm` (mô hình MVVM chuẩn, render GPU bằng Skia, dùng DataGrid native cho danh sách profile).
- **Database:** SQLite (dùng `Microsoft.Data.Sqlite` hoặc EF Core SQLite kèm Migration tự động).
- **Local API Server:** ASP.NET Core Minimal API (Kestrel) nhúng chạy nền trong tiến trình của app.
- **Kiến trúc:** Modular Monolith tách biệt hoàn toàn lớp nghiệp vụ, hạ tầng hệ điều hành và giao diện.

### Cấu trúc thư mục giải pháp (Solution Structure)

    ManagerProfile.sln
    ├── src/
    │   ├── ManagerProfile.Core/              # Entities, Interfaces, ValueObjects, Fingerprint presets, Domain logic
    │   ├── ManagerProfile.Infrastructure/    # SQLite DB, Local Proxy Bridge, Browser Discovery, Core Downloader, Cloud Sync
    │   ├── ManagerProfile.Platform/          # OS-specific Interop (Windows JobObject/Win32, macOS CGEvent/Process, Linux X11/killpg)
    │   ├── ManagerProfile.Api/               # Embedded Kestrel Local REST API (CDP bridge cho Playwright/Puppeteer/Python)
    │   └── ManagerProfile.Desktop/           # Avalonia UI (Views, ViewModels, Themes, Assets, App entry point)
    ├── tests/
    │   ├── ManagerProfile.Core.Tests/        # Unit tests cho Fingerprint, Storage, Domain
    │   └── ManagerProfile.Infra.Tests/       # Integration tests cho Proxy Bridge, Browser Launcher, Local API
    └── docs/
        └── CHANGELOG.md                      # Nhật ký thay đổi cập nhật sau mỗi Phase

---

## 3. QUY TẮC LÀM VIỆC BẮT BUỘC (WORKFLOW)
1. **Thực thi tuần tự theo từng Task:** Không nhảy cóc, không gộp nhiều task vào một lần commit. Hoàn thành xong mỗi task phải dừng lại, báo cáo kết quả test và chờ tôi duyệt trước khi sang task tiếp theo.
2. **Git Branching:** Mỗi task tạo một nhánh riêng đúng tên quy định (`feat/...`).
3. **TDD & Kiểm thử tự động:** Viết Unit Test / Integration Test cho mọi logic lõi (Repository, Fingerprint consistency, Local Proxy Bridge, CLI Args mapping, Local API). Chỉ đánh dấu hoàn thành task khi `dotnet build` và `dotnet test` pass 100%.
4. **An toàn tiến trình & Độc lập nền tảng:** Mọi lời gọi OS API (Win32, macOS, Linux) phải bọc qua Interface trong `ManagerProfile.Platform` và dùng `OperatingSystem.IsWindows()/IsMacOS()/IsLinux()` để không lỗi build trên các hệ điều hành khác.
5. **Tối giản Dependency:** Hạn chế thêm thư viện ngoài không cần thiết; ưu tiên thư viện chuẩn của .NET 8.

---

## 4. LỘ TRÌNH PHÁT TRIỂN & DANH SÁCH TASK CHI TIẾT

### GIAI ĐOẠN 1: Nền tảng, Database & Hệ thống Quản lý Lõi Trình Duyệt
*Mục tiêu: Dựng khung ứng dụng Native Avalonia, quản lý dữ liệu profile cô lập và nhận diện/tải lõi trình duyệt.*

- **Task 1.1 (`feat/native-avalonia-shell`):**
  - Khởi tạo Solution `.NET 8 + Avalonia UI` theo đúng cấu trúc thư mục ở Mục 2.
  - Thiết kế Schema SQLite & Migration cho các bảng: `Profiles`, `Groups`, `Tags`, `ProfileTags`, `Proxies`, `BrowserCores`, `Extensions`, `AppSettings`.
  - Xây dựng Repository Layer + Unit Test CRUD đầy đủ.
- **Task 1.2 (`feat/browser-discovery-core`):**
  - Xây dựng `IBrowserDetector` tự động quét đường dẫn cài đặt mặc định trên Windows/macOS/Linux cho: **Chrome**, **Edge**, **Brave**, **Cốc Cốc** (hỗ trợ người dùng cấu hình đường dẫn thủ công).
  - Xây dựng `ICoreManager` quản lý thư mục `cores/`: cho phép tải, giải nén, kiểm tra checksum và quản lý nhiều phiên bản **lõi Chromium nhẹ dựng sẵn** (`fingerprint-chromium` / Ungoogled Chromium).
- **Task 1.3 (`feat/profile-storage-fingerprint`):**
  - Xây dựng `IProfileStorageService`: tạo/nhân bản/xóa thư mục `user-data-dir` cô lập hoàn toàn theo từng profile và loại trình duyệt (tránh lỗi xung đột dữ liệu khi đổi trình duyệt); hỗ trợ Import/Export Cookie (JSON, Netscape), Bookmark và danh sách Extension.
  - Xây dựng `IFingerprintGenerator`: sinh bộ thông số nhất quán theo Seed dựa trên tập preset phần cứng thật (OS, User-Agent, Screen, WebGL Vendor/Renderer, Canvas noise, AudioContext, Font, ClientRects, HardwareConcurrency, DeviceMemory).
  - Viết Unit Test đảm bảo không bao giờ sinh ra tổ hợp mâu thuẫn (ví dụ: UA Windows nhưng GPU Apple Silicon).

---

### GIAI ĐOẠN 2: Local Proxy Bridge, Trình khởi chạy Đa Trình Duyệt & Local API
*Mục tiêu: Khởi chạy mượt cả 5 loại trình duyệt qua proxy có xác thực, quản lý tiến trình sạch sẽ và mở cổng automation.*

- **Task 2.1 (`feat/local-proxy-bridge`):**
  - Viết `LocalProxyBridge` chạy socket bất đồng bộ (`127.0.0.1:<dynamic-port>`) làm cầu nối chuyển tiếp lưu lượng sang proxy thật (hỗ trợ HTTP, HTTPS, SOCKS5 có `user:pass`). Xử lý xác thực ngầm hoàn toàn để trình duyệt không bao giờ hiện popup đăng nhập proxy.
  - Viết `ProxyCheckerService`: kiểm tra sống/chết, đo độ trễ (ms) và tra cứu GeoIP (IP thực, Country, Timezone, Locale) để tự động đồng bộ vào profile.
- **Task 2.2 (`feat/chromium-driver-adapter`):**
  - Xây dựng `IBrowserLauncher` và `ChromiumLauncher` hỗ trợ 2 chế độ:
    - *System Browsers (Chrome, Edge, Brave, Cốc Cốc):* ánh xạ CLI flags riêng (tắt first-run, tắt Brave Shields/Rewards nếu cấu hình, gán `--user-data-dir`, `--proxy-server`, `--load-extension`, `--remote-debugging-port`) + kết nối CDP ngay khi mở để ghi đè Timezone, Locale, Geolocation, User-Agent.
    - *Embedded Portable Core (`fingerprint-chromium`):* truyền đầy đủ bộ cờ Antidetect tầng C++ (Fingerprint seed, WebGL, Canvas, Audio, Font, WebRTC policy) + ẩn dấu vết automation (`navigator.webdriver`).
  - Tự động cấp phát `remote-debugging-port` không trùng lặp cho mỗi profile đang chạy.
- **Task 2.3 (`feat/cross-os-process-manager`):**
  - Xây dựng `IProcessManager` quản lý vòng đời tiến trình đa nền tảng:
    - Windows: gom toàn bộ tiến trình con của trình duyệt vào **Windows Job Object** (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`).
    - macOS / Linux: gom vào **Process Group** (`setpgid` / `killpg`).
  - Đảm bảo khi tắt profile hoặc app chính bị đóng/crash đột ngột, 100% tiến trình con và cổng Local Proxy được giải phóng sạch sẽ, không rò rỉ RAM và không khóa file SQLite trong `user-data-dir`.
  - Theo dõi trạng thái tiến trình và đo mức tiêu thụ RAM theo thời gian thực.
- **Task 2.4 (`feat/local-rest-api`):**
  - Nhúng Kestrel Minimal API chạy cục bộ (mặc định `http://127.0.0.1:19995`, cho phép đổi port).
  - Cung cấp các endpoints chuẩn REST:
    - `GET /api/v1/profiles`, `POST /api/v1/profiles`, `PUT /api/v1/profiles/{id}`, `DELETE /api/v1/profiles/{id}`
    - `POST /api/v1/profiles/{id}/start` (trả về `pid`, `remote_debugging_port`, `ws_endpoint`, `proxy_local_port`)
    - `POST /api/v1/profiles/{id}/stop`, `GET /api/v1/profiles/{id}/status`
  - Viết Integration Test kiểm chứng luồng gọi API -> mở trình duyệt -> kết nối CDP thành công.

---

### GIAI ĐOẠN 3: Giao diện Native Desktop (Avalonia UI)
*Mục tiêu: Hoàn thiện giao diện người dùng mượt mà, trực quan, thay thế hoàn toàn GPM Login cho sử dụng thực tế.*

- **Task 3.1 (`feat/ui-avalonia-dashboard`):**
  - Thiết kế bố cục chính (Sidebar điều hướng + Topbar tìm kiếm/lọc nhanh + DataGrid danh sách profile).
  - DataGrid hiển thị: Checkbox chọn hàng loạt, Tên profile, Icon & Loại trình duyệt (Chrome/Edge/Brave/Cốc Cốc/Core nhẹ), Group/Tag, Proxy & Quốc gia, Trạng thái (Running/Stopped + RAM), Nút Start/Stop nhanh.
  - Hỗ trợ mở/đóng hàng loạt, lọc theo Group/Tag/Trình duyệt/Trạng thái, hỗ trợ Dark/Light theme.
- **Task 3.2 (`feat/ui-profile-proxy-editor`):**
  - Dialog Tạo/Sửa Profile: chọn Browser Engine (tự động ẩn/hiện mục cấu hình Antidetect C++ tùy theo lõi được chọn), chọn/random Fingerprint, cấu hình Proxy, Extension, Cookie và Ghi chú.
  - Màn hình **Kho Proxy:** nhập hàng loạt theo định dạng `type://ip:port:user:pass`, nút Check Live hàng loạt, gán nhanh cho nhóm profile.
  - Màn hình **Quản lý Extension** & **Quản lý Lõi Trình Duyệt (Core Manager):** xem trạng thái trình duyệt hệ thống tìm thấy và tải/xóa các phiên bản lõi Chromium nhẹ.
- **Task 3.3 (`feat/ui-native-window-tiling`):**
  - Xây dựng `IWindowManager` sắp xếp các cửa sổ trình duyệt đang chạy theo lưới (Grid N×M), chia đều (Tile) hoặc xếp tầng (Cascade) tự động khớp độ phân giải màn hình hiện tại (Win32 `SetWindowPos`, macOS Accessibility/AppleScript, Linux X11/`wmctrl`).

---

### GIAI ĐOẠN 4: Tính năng Tùy biến Mở rộng & Đóng gói Native
*Mục tiêu: Hoàn thiện các tính năng nâng cao vượt trội bản GPM tiêu chuẩn và đóng gói bộ cài đa nền tảng.*

- **Task 4.1 (`feat/ext-resource-limiter`):**
  - Cho phép cấu hình theo từng profile: chặn tải ảnh, video, font nặng hoặc media (qua CDP Network Interception / cờ khởi chạy) và đặt trần giới hạn tài nguyên (RAM/CPU priority) để nuôi số lượng lớn profile ổn định.
- **Task 4.2 (`feat/ext-window-sync`):**
  - Xây dựng **Window Synchronizer** qua lớp `IInputHook`: chọn 1 cửa sổ chính (Master) và nhiều cửa sổ phụ (Slave).
  - Bắt sự kiện click chuột, di chuyển, cuộn trang và nhập bàn phím trên Master, quy đổi theo tỷ lệ tọa độ khung hình và phát song song sang các Slave theo thời gian thực (ưu tiên hoàn thiện Win32 Hook cho Windows trước, tách interface sẵn sàng cho `CGEventTap` trên macOS và X11 trên Linux).
- **Task 4.3 (`feat/ext-cloud-sync`):**
  - Xây dựng module đồng bộ profile lên lưu trữ tự chủ (**S3 / Cloudflare R2 / SFTP VPS**).
  - Khi nén thư mục `user-data-dir`, tự động loại trừ các thư mục rác (`Cache`, `Code Cache`, `GPUCache`, `GrShaderCache`, `Service Worker/CacheStorage`) để giảm >= 70% dung lượng.
  - Tích hợp cơ chế khóa phiên (distributed lock file) tránh xung đột/ghi đè dữ liệu khi chạy trên nhiều máy.
- **Task 4.4 (`feat/ext-automation-packaging`):**
  - Tích hợp trình lập lịch (Cron Scheduler) cho phép gắn script/AI Agent bên ngoài (Python/Node/Executable) chạy tự động theo lịch trên từng nhóm profile qua Local API.
  - Hỗ trợ chế độ **Remote Linux Headless Node** (gửi lệnh điều khiển qua REST API tới worker chạy ẩn trên VPS Linux).
  - Tạo script build & đóng gói bộ cài native hoàn chỉnh cho 3 nền tảng: `.exe` (Windows Installer/Portable), `.dmg` (macOS), `AppImage` (Linux).

---

## 5. TIÊU CHÍ NGHIỆM THU TỔNG THỂ (DEFINITION OF DONE)
1. **Hiệu năng Native:** App khởi động nhanh, tiêu thụ < 80 MB RAM khi nhàn rỗi, không có thành phần Web/WebView.
2. **Đa trình duyệt ổn định:** Khởi chạy, cô lập dữ liệu và đi qua Local Proxy Bridge thành công trên Chrome, Edge, Brave, Cốc Cốc và lõi Chromium nhẹ dựng sẵn.
3. **Antidetect đạt chuẩn:** Profile chạy bằng lõi Chromium nhẹ dựng sẵn vượt qua kiểm tra tính nhất quán trên Pixelscan, CreepJS, BrowserLeaks (không lệch OS/GPU, không rò rỉ WebRTC, khớp Timezone/Locale theo IP proxy).
4. **Không rò rỉ tài nguyên:** Mở đồng thời 10 profile rồi tắt đột ngột app chính -> 100% tiến trình trình duyệt con và cổng Local Proxy tự hủy trong < 3 giây.
5. **Automation & Sync:** Script ngoài kết nối qua Local API/CDP hoạt động mượt; Cloud Sync nén giảm >= 70% dung lượng và không ghi đè dữ liệu khi mở song song.

---

## 6. LỆNH BẮT ĐẦU
Hãy xác nhận bạn đã hiểu toàn bộ kiến trúc và quy tắc làm việc, sau đó **bắt đầu thực hiện ngay Task 1.1 (`feat/native-avalonia-shell`)**:
1. Tạo nhánh `feat/native-avalonia-shell`.
2. Khởi tạo Solution, các project con và cấu hình Avalonia UI + SQLite + Migration + Repository.
3. Viết và chạy Unit Test chứng minh toàn bộ CRUD database hoạt động chính xác.
4. Báo cáo lại cấu trúc đã tạo, kết quả `dotnet build` / `dotnet test`, và dừng lại chờ tôi duyệt trước khi sang Task 1.2.