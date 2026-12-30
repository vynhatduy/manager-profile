# Tài liệu Kết nối & Tích hợp Local REST API (`ManagerProfile`)

Tài liệu này mô tả **chính xác 100% theo mã nguồn hiện tại** (`src/ManagerProfile.Api/`, `src/ManagerProfile.Core/`, `src/ManagerProfile.Node/`) toàn bộ giao diện **Local REST API** dùng để điều khiển **Antidetect Browser** và **Box Cloud Phone** từ script tự động hóa (Python, Node.js, Playwright, Puppeteer, ADB/Appium hoặc AI Agent).

> **Ngôn ngữ:** [English](../en/API_REFERENCE.md) | **Tiếng Việt**
>
> **Liên kết nhanh:** [README.vi.md](../../README.vi.md) · [Hướng dẫn Sử dụng](USER_GUIDE.md) · [Vận hành & Xử lý Sự cố](MAINTENANCE_AND_OPS.md) · [Kiến trúc & Phát triển](ARCHITECTURE_AND_DEV.md)

---

## 1. Tổng quan Kết nối & Quy chuẩn

### 1.1 Địa chỉ mặc định & Đổi cổng

| Thông số | Giá trị / Khóa cấu hình | Ghi chú theo mã nguồn |
| :--- | :--- | :--- |
| Host mặc định | `127.0.0.1` | Định nghĩa tại `LocalApiDefaults.DefaultHost`. Chấp nhận `localhost` (ánh xạ sang loopback `127.0.0.1`). |
| Cổng mặc định | `19995` | Định nghĩa tại `LocalApiDefaults.DefaultPort`. |
| URL mặc định | `http://127.0.0.1:19995` | Chạy nhúng trong `ManagerProfile.Desktop` hoặc daemon `ManagerProfile.Node`. |
| Khóa `AppSettings` đổi cổng | `api.port` | `LocalApiOptions.PortSettingKey`. Trong `LocalApiServer`, giá trị hợp lệ là `0–65535` (`0` cho OS tự cấp cổng). Trên giao diện **Cài đặt**, validation giới hạn **`1024–65535`**. Thay đổi có hiệu lực sau khi khởi động lại app. |
| Header xác thực | `X-API-Key: <secret>` | Đọc từ `LocalApiOptions.ApiKey` hoặc từ `AppSettings` (`api.require_auth='true'` + `api.key`). Có thể bật/tắt, tạo mới và sao chép ngay trong **`Cài đặt`** (hiệu lực tức thì sau khi Lưu). So sánh constant-time bằng `CryptographicOperations.FixedTimeEquals` cho mọi route `/api/v1/*`. |
| Bind non-loopback | `--host 0.0.0.0 --allow-non-loopback --api-key <secret>` | Chỉ cho phép trên `ManagerProfile.Node` (`AllowNonLoopbackHost = true`, `RequireApiKeyForNonLoopback = true`). Không có `ApiKey` server sẽ từ chối khởi động. |

> **An toàn mặc định trên Desktop:** `AppServices` khởi tạo `LocalApiServer` với `AllowNonLoopbackHost = false`, do đó API chỉ lắng nghe địa chỉ loopback cục bộ (`127.0.0.1` / `localhost`) và không mở cổng ra mạng LAN hay Internet.

### 1.2 Quy chuẩn JSON & Enum

Theo cấu hình `ConfigureSerializer` trong `src/ManagerProfile.Api/LocalApiServer.cs`:

- **Tên trường JSON:** `snake_case` (`JsonNamingPolicy.SnakeCaseLower` cho cả property và dictionary key). Khi đọc request, server bật `PropertyNameCaseInsensitive = true`.
- **Hiển thị trường `null`:** `DefaultIgnoreCondition = JsonIgnoreCondition.Never` (các trường có giá trị `null` vẫn xuất hiện trong JSON response).
- **Enum:** Dùng `JsonStringEnumConverter()` mặc định, nên **giá trị enum là chuỗi PascalCase/đúng chính tả định nghĩa trong C#** (ví dụ: `"Android"`, `"iOS"`, `"Balanced"`, `"PortableChromium"`, `"Tap"`, `"Home"`), không chuyển sang `snake_case`.
- **Ngoại lệ bên trong chuỗi `fingerprint_json`:** Trường `fingerprint_json` của profile là một **chuỗi JSON** được tuần tự hóa riêng bởi `FingerprintProfile.ToJson()` với `camelCase` và enum `camelCase` (ví dụ `"windows"`, `"disableNonProxiedUdp"`). Trong khi đó `device_spec` trên API Cloud Phone là **object JSON** được trả trực tiếp qua `LocalApiServer.JsonOptions` nên các khóa bên trong vẫn là `snake_case`.

### 1.3 Định dạng Response lỗi & Bảng mã HTTP

Mọi response lỗi trả về `Content-Type: application/json; charset=utf-8` theo record `ApiErrorResponse`:

```json
{
  "error": "validation_error",
  "message": "Profile name is required.",
  "details": null
}
```

| Mã HTTP | Khi nào xảy ra | Ví dụ mã `error` |
| :--- | :--- | :--- |
| `200 OK` | Truy vấn, cập nhật, start/stop/reboot, gửi input hoặc lấy ảnh PNG thành công. | — |
| `201 Created` | Tạo mới profile (`POST /api/v1/profiles`), phone (`POST /api/v1/phones`) hoặc cài app (`POST /api/v1/phones/{id}/apps/install`). Có header `Location`. | — |
| `204 No Content` | Xóa profile hoặc phone thành công (`DELETE`). | — |
| `400 Bad Request` | JSON lỗi, thiếu trường bắt buộc, GUID sai, enum không hợp lệ, FK không tồn tại, `resource_limits` hoặc `fingerprint_json` sai, thiếu browser core/dependency. | `bad_request`, `invalid_json`, `validation_error`, `invalid_profile_id`, `invalid_phone_id`, `invalid_group_id`, `invalid_proxy_id`, `invalid_browser_core_id`, `invalid_tag_id`, `invalid_extension_id`, `invalid_status`, `invalid_os`, `invalid_provider_id`, `invalid_fingerprint`, `inconsistent_fingerprint`, `invalid_resource_limits`, `browser_dependency_not_ready`, `browser_core_not_found`, `browser_executable_not_found` |
| `401 Unauthorized` | Thiếu hoặc sai header `X-API-Key` khi server đã bật `ApiKey`. | `unauthorized` |
| `404 Not Found` | Không tìm thấy profile hoặc phone theo GUID. | `not_found` |
| `409 Conflict` | Xung đột trạng thái (đang chạy khi xóa không có `?force=true`, đổi `browser_engine` khi đang chạy, start khi đã chạy, thao tác app/input/screenshot khi chưa chạy, lỗi cài app). | `profile_running`, `profile_already_running`, `phone_running`, `phone_already_running`, `phone_not_running`, `phone_not_started`, `install_failed` |
| `500 Internal Server Error` | Lỗi không mong đợi hoặc trình duyệt thoát sớm/không khởi chạy được. | `internal_error`, `browser_launch_failed` |
| `501 Not Implemented` | Provider Cloud Phone chưa hỗ trợ thao tác (ví dụ 4 slot Giai đoạn 2 hoặc chạy iOS trên `RedroidDocker`). | `provider_not_supported` |
| `502 Bad Gateway` | Proxy/VPN Kill-Switch chặn mở trình duyệt do proxy/VPN chết/timeout/sai xác thực, hoặc gọi đổi IP proxy thất bại. | `proxy_unreachable`, `proxy_rotate_failed`, `vpn_unreachable` |
| `503 Service Unavailable` | Instance API không được gắn dịch vụ Cloud Phone (`LocalApiDependencies.PhoneManager` hoặc `PhoneAppCatalog` là `null`), thiếu `ProxyChecker`/`VpnProfiles`/`VpnChecker`, hoặc thiếu binary `sing-box`. | `phone_service_unavailable`, `service_unavailable`, `vpn_binary_missing` |
| `504 Gateway Timeout` | Trình duyệt không mở cổng CDP đúng thời gian chờ (`TimeoutException`). | `browser_launch_timeout` |

### 1.4 Kiểm tra sức khỏe (`GET /api/v1/health`)

**Request:**
```http
GET /api/v1/health HTTP/1.1
Host: 127.0.0.1:19995
```

**Response (`200 OK`):**
```json
{
  "status": "ok",
  "version": "1.0.0.0",
  "active_sessions": 1,
  "listening_url": "http://127.0.0.1:19995",
  "timestamp": "2026-12-28T02:30:00.1234567+00:00"
}
```

*(Lưu ý: `version` đọc từ `Assembly.GetExecutingAssembly().GetName().Version?.ToString()`, fallback `"1.0.0"`.)*

---

## 2. Nhóm API Antidetect Browser (`/api/v1/profiles/*`)

### 2.1 Bảng tổng hợp Endpoint

| Method | Path | Query Params | Mô tả |
| :--- | :--- | :--- | :--- |
| `GET` | `/api/v1/health` | — | Kiểm tra trạng thái server, version, số session browser đang chạy |
| `GET` | `/api/v1/profiles` | `groupId` / `group_id`, `tag` (GUID hoặc tên), `status`, `search` | Liệt kê danh sách profile đang hoạt động (loại trừ Thùng rác) |
| `GET` | `/api/v1/profiles/trash` | — | Liệt kê danh sách profile đang nằm trong Thùng rác |
| `DELETE` | `/api/v1/profiles/trash` | — | Dọn sạch toàn bộ Thùng rác (xóa hẳn SQLite + `user-data-dir`) |
| `POST` | `/api/v1/profiles/clean-cache` | — | Dọn Cache hàng loạt (tất cả hoặc theo `profile_ids`), bỏ qua profile đang chạy |
| `GET` | `/api/v1/profiles/{id}` | — | Lấy chi tiết một profile đang hoạt động (`404` nếu đang trong Thùng rác) |
| `POST` | `/api/v1/profiles` | — | Tạo profile mới (tự sinh fingerprint & `user-data-dir`) |
| `PUT` | `/api/v1/profiles/{id}` | — | Cập nhật thông tin profile, proxy, extensions, tags, `resource_limits` |
| `DELETE` | `/api/v1/profiles/{id}` | `permanent=true\|false`, `force=true\|false` | Mặc định chuyển vào Thùng rác (giữ `user-data-dir`); thêm `?permanent=true` để xóa vĩnh viễn DB + đĩa |
| `POST` | `/api/v1/profiles/{id}/restore` | — | Khôi phục profile từ Thùng rác (`409` nếu không ở trong Thùng rác) |
| `POST` | `/api/v1/profiles/{id}/clean-cache` | — | Dọn Cache an toàn cho 1 profile (`409` nếu đang chạy) |
| `POST` | `/api/v1/profiles/{id}/start` | — | Mở trình duyệt, tự chuẩn bị gói browser (nếu có `BrowserDependencyService`), bật `LocalProxyBridge` & CDP |
| `POST` | `/api/v1/profiles/{id}/stop` | — | Dừng cây tiến trình trình duyệt, đóng proxy bridge và giải phóng debug port |
| `POST` | `/api/v1/profiles/{id}/rotate-proxy` | — | Gửi yêu cầu đổi IP tới `RotateIpUrl` của proxy đang gắn với profile và tự động check GeoIP mới |
| `GET` | `/api/v1/profiles/{id}/status` | — | Lấy trạng thái chạy, `pid`, `ram_bytes`, `process_count`, `over_memory_limit`, `ws_endpoint` |

### 2.2 Giá trị Enum hợp lệ (Browser)

| Enum | Giá trị hợp lệ |
| :--- | :--- |
| `BrowserEngineType` | `Chrome`, `Edge`, `Brave`, `CocCoc`, `PortableChromium` |
| `FingerprintOs` | `Windows`, `MacOS`, `Linux` |
| `ProfileStatus` | `Stopped`, `Starting`, `Running`, `Stopping`, `Error` |
| `ProcessCpuPriority` | `Normal`, `BelowNormal`, `Idle` |
| `RamOptimizationMode` | `Standard`, `Balanced`, `UltraLowRam` |
| `WebRtcPolicy` | `Default`, `DisableNonProxiedUdp`, `ProxyOnly`, `Disabled` |

### 2.3 Chi tiết từng Endpoint Browser

#### `GET /api/v1/profiles`

- Hỗ trợ lọc kết hợp qua query string:
  - `groupId` (hoặc `group_id`): GUID nhóm.
  - `tag`: GUID hoặc tên thẻ (không tìm thấy tên thẻ sẽ trả về mảng rỗng `[]`).
  - `status`: một trong các giá trị `ProfileStatus`.
  - `search`: tìm kiếm không phân biệt hoa/thường theo `name` hoặc `notes`.
- **Response (`200 OK`):** Mảng các object `ProfileResponse` (cấu trúc giống `GET /api/v1/profiles/{id}`).

#### `GET /api/v1/profiles/{id}`

**Response (`200 OK` — `ProfileResponse`):**
```json
{
  "id": "6eccb392-d9c4-4a56-908e-101f2dfe64ca",
  "name": "Shop-01",
  "group_id": null,
  "proxy_id": null,
  "browser_core_id": null,
  "browser_engine": "Chrome",
  "user_data_dir": "/home/user/.local/share/ManagerProfile/profiles/6eccb392-d9c4-4a56-908e-101f2dfe64ca/chrome",
  "fingerprint_seed": "a1b2c3d4e5f60708",
  "fingerprint_json": "{\"seed\":\"a1b2c3d4e5f60708\",\"targetOs\":\"linux\",...}",
  "resource_limits": {
    "block_images": false,
    "block_media": false,
    "block_fonts": false,
    "blocked_url_patterns": [],
    "cpu_priority": "Normal",
    "max_memory_mb": 0,
    "disable_gpu": false,
    "low_ram_mode": true,
    "max_renderer_processes": 3,
    "disk_cache_size_bytes": 52428800,
    "ram_optimization_mode": "Balanced",
    "auto_purge_enabled": true,
    "auto_purge_interval_seconds": 90
  },
  "extension_ids": [],
  "tag_ids": [],
  "startup_url": "https://example.com",
  "startup_urls": ["https://example.com"],
  "notes": null,
  "status": "Stopped",
  "last_started_at": null,
  "last_stopped_at": null,
  "created_at": "2026-12-28T02:00:00+00:00",
  "updated_at": "2026-12-28T02:00:00+00:00"
}
```

- **Mã lỗi thường gặp:** `400` (`invalid_profile_id`), `404` (`not_found`).

#### `POST /api/v1/profiles`

- Bắt buộc gửi JSON body có `name` không rỗng.
- Nếu không truyền `browser_engine`, mặc định là `Chrome`.
- Nếu không truyền `fingerprint_json`, hệ thống tự sinh bằng `IFingerprintGenerator.Generate(...)` với `target_os` mặc định theo OS máy chủ và tự kế thừa `timezone`/`locale` từ proxy (nếu proxy khác `Direct`).
- Nếu truyền `fingerprint_json`, server sẽ parse và chạy `FingerprintConsistencyValidator.Validate(...)` (sai sẽ trả `400` với `error = "inconsistent_fingerprint"` và mảng `details`).
- `startup_urls` phải là URL `http://` hoặc `https://` hợp lệ.

**Request mẫu:**
```json
{
  "name": "Playwright-Demo",
  "browser_engine": "PortableChromium",
  "group_id": null,
  "proxy_id": null,
  "target_os": "Windows",
  "timezone": "Asia/Ho_Chi_Minh",
  "locale": "vi-VN",
  "startup_urls": ["https://example.com"],
  "resource_limits": {
    "block_images": false,
    "block_media": false,
    "block_fonts": false,
    "blocked_url_patterns": ["*doubleclick.net*"],
    "cpu_priority": "Normal",
    "max_memory_mb": 1024,
    "disable_gpu": false,
    "ram_optimization_mode": "Balanced",
    "auto_purge_enabled": true,
    "auto_purge_interval_seconds": 90
  },
  "notes": "Tạo qua API"
}
```

- **Response:** `201 Created` (Header `Location: /api/v1/profiles/{id}`) trả về `ProfileResponse`.
- **Mã lỗi thường gặp:** `400` (`validation_error`, `invalid_json`, `invalid_group_id`, `invalid_proxy_id`, `invalid_browser_core_id`, `invalid_tag_id`, `invalid_extension_id`, `invalid_fingerprint`, `inconsistent_fingerprint`, `invalid_resource_limits`).

#### `PUT /api/v1/profiles/{id}`

- Chỉ cập nhật các trường khác `null` được gửi lên (`UpdateProfileRequest`).
- Để gỡ liên kết `group_id`, `proxy_id`, hoặc `browser_core_id`, truyền GUID rỗng `"00000000-0000-0000-0000-000000000000"`.
- Không thể đổi `browser_engine` khi profile đang chạy (`409 profile_running`).
- **Response:** `200 OK` trả về `ProfileResponse`.
- **Mã lỗi thường gặp:** `400`, `404`, `409` (`profile_running`).

#### `DELETE /api/v1/profiles/{id}?permanent=true&force=true`

- **Mặc định (`permanent=false`):** chuyển profile vào Thùng rác (`deleted_at_utc` được gán UTC hiện tại) và **giữ nguyên** thư mục `<profiles_root>/<id>/<engine>/` để có thể khôi phục nguyên vẹn Cookie/phiên đăng nhập. Trả `404` nếu profile đã ở trong Thùng rác.
- **Xóa vĩnh viễn (`permanent=true`):** xóa hẳn bản ghi trong SQLite và dọn sạch thư mục dữ liệu `<profiles_root>/<id>/<engine>/` (chấp nhận cả profile đang hoạt động lẫn trong Thùng rác).
- Nếu profile đang chạy và không truyền `?force=true`, server trả `409 profile_running`.
- **Response:** `204 No Content`.
- **Mã lỗi thường gặp:** `400`, `404`, `409` (`profile_running`).

#### `GET /api/v1/profiles/trash`

- Trả về mảng `ProfileResponse` (kèm trường `deleted_at_utc`) của toàn bộ hồ sơ đang nằm trong Thùng rác, sắp xếp mới xóa nhất trước.

#### `POST /api/v1/profiles/{id}/restore`

- Khôi phục một hồ sơ từ Thùng rác về trạng thái hoạt động (`deleted_at_utc = null`).
- **Response:** `200 OK` trả về `ProfileResponse`. Trả `404` nếu không tồn tại, `409` (`profile_not_in_trash`) nếu hồ sơ chưa bị xóa mềm.

#### `DELETE /api/v1/profiles/trash`

- Dọn sạch toàn bộ hồ sơ trong Thùng rác (xóa cứng bản ghi SQLite và dọn sạch thư mục `user-data-dir` tương ứng).
- **Response (`200 OK` — `EmptyTrashResponse`):**
```json
{
  "deleted_count": 3,
  "deleted_storage_count": 3
}
```

#### `POST /api/v1/profiles/{id}/clean-cache`

- Dọn các thư mục rác Chromium (`Cache`, `Code Cache`, `GPUCache`, `GrShaderCache`, `DawnCache`, `ShaderCache`, `Crashpad`, `Service Worker/CacheStorage` và lock file cũ) trong `user-data-dir` dựa trên `ProfileArchiveExcludeRules`.
- Giữ nguyên tuyệt đối `Cookies`, `Local Storage`, `IndexedDB`, `Login Data`, `Bookmarks`, `Preferences`, `Extensions` và `Service Worker/ScriptCache`.
- Trả **`409 Conflict`** (`error: "profile_running"`) nếu hồ sơ đang chạy; `404` nếu không tồn tại hoặc đang ở Thùng rác.
- **Response (`200 OK` — `CleanCacheResponse`):**
```json
{
  "cleaned_profiles_count": 1,
  "skipped_running_count": 0,
  "deleted_files_count": 142,
  "freed_bytes": 84934656
}
```

#### `POST /api/v1/profiles/clean-cache`

- Request body tùy chọn (`{ "profile_ids": ["..."] }`; để trống sẽ quét toàn bộ profile đang dừng và chưa vào Thùng rác).
- Tự động bỏ qua các profile đang chạy (`skipped_running_count`).
- **Response:** `200 OK` trả về `CleanCacheResponse`.

#### `POST /api/v1/profiles/{id}/start`

- Request body có thể **để trống**.
- Trên `ManagerProfile.Node` chạy cờ `--headless`, trường `headless` mặc định là `true` nếu client không truyền.

**Request mẫu:**
```json
{
  "headless": false,
  "start_url": "https://example.com",
  "startup_urls": [],
  "disable_brave_shields_and_rewards": true,
  "timezone_override": null,
  "locale_override": null,
  "window_bounds": {
    "x": 0,
    "y": 0,
    "width": 1280,
    "height": 800
  },
  "extra_arguments": [],
  "bypass_kill_switch": false,
  "auto_rotate_before_launch": false
}
```

- `bypass_kill_switch` *(mặc định `false`)*: đặt `true` nếu muốn chủ động bỏ qua bước kiểm tra Proxy Kill-Switch (fail-closed) trước khi mở trình duyệt.
- `auto_rotate_before_launch` *(mặc định `false`)*: đặt `true` để tự gọi `RotateIpUrl` của proxy xoay và cập nhật GeoIP mới nhất trước khi mở trình duyệt.
- Khi **Proxy Kill-Switch** đang bật (`proxy.kill_switch_enabled`, mặc định `true`) và proxy chết/timeout (8s)/sai xác thực, server chặn không mở trình duyệt và trả **`502 Bad Gateway`** kèm `error: "proxy_unreachable"`.

**Response (`200 OK` — `StartProfileResponse`):**
```json
{
  "profile_id": "6eccb392-d9c4-4a56-908e-101f2dfe64ca",
  "pid": 24180,
  "remote_debugging_port": 49812,
  "ws_endpoint": "ws://127.0.0.1:49812/devtools/browser/5c7d2f0e-1234-4abc-9def-001122334455",
  "proxy_local_port": 51234,
  "status": "Running"
}
```

- `proxy_local_port` là `null` khi profile chạy Direct (không gắn proxy hoặc proxy loại `Direct`).
- **Mã lỗi thường gặp:** `400` (`browser_dependency_not_ready`, `browser_core_not_found`, `browser_executable_not_found`, `validation_error`), `404`, `409` (`profile_already_running`), `500` (`browser_launch_failed`), `502` (`proxy_unreachable`), `504` (`browser_launch_timeout`).

#### `POST /api/v1/profiles/{id}/rotate-proxy`

- Gọi HTTP GET trực tiếp tới `RotateIpUrl` của proxy đang gắn với profile (timeout 15s), sau đó tự động kiểm tra lại Live/GeoIP (`ip`, `country_code`, `timezone`, `locale`, `latency_ms`) và lưu vào SQLite.
- **Response (`200 OK` — `RotateProxyResponse`):**
```json
{
  "profile_id": "6eccb392-d9c4-4a56-908e-101f2dfe64ca",
  "proxy_id": "8b72c9f1-3e2d-4a12-901a-6a1d5e210001",
  "success": true,
  "new_ip": "203.0.113.55",
  "country_code": "US",
  "timezone": "America/New_York",
  "locale": "en-US",
  "latency_ms": 48,
  "rotated_at_utc": "2026-12-28T03:00:00+00:00",
  "message": "Đã đổi IP thành công: 203.0.113.55 (US, 48 ms)."
}
```
- **Mã lỗi thường gặp:** `400` (`invalid_profile_id`, `proxy_not_assigned`, `rotate_url_missing`), `404` (`not_found`, `proxy_not_found`), `502` (`proxy_rotate_failed`), `503` (`service_unavailable`).

#### `POST /api/v1/profiles/{id}/stop`

- Đóng sạch CDP WebSocket, dừng cây tiến trình trình duyệt (Job Object / Process Group), dừng `LocalProxyBridge` và trả debug port về pool.
- **Response (`200 OK` — `StopProfileResponse`):**
```json
{
  "profile_id": "6eccb392-d9c4-4a56-908e-101f2dfe64ca",
  "stopped": true,
  "status": "Stopped"
}
```
- **Mã lỗi thường gặp:** `400`, `404`.

#### `GET /api/v1/profiles/{id}/status`

**Response (`200 OK` — `ProfileStatusResponse`):**
```json
{
  "profile_id": "6eccb392-d9c4-4a56-908e-101f2dfe64ca",
  "status": "Running",
  "pid": 24180,
  "ram_bytes": 284164096,
  "process_count": 6,
  "remote_debugging_port": 49812,
  "ws_endpoint": "ws://127.0.0.1:49812/devtools/browser/5c7d2f0e-1234-4abc-9def-001122334455",
  "proxy_local_port": 51234,
  "started_at": "2026-12-28T02:10:00+00:00",
  "last_stopped_at": null,
  "over_memory_limit": false,
  "network_mode": "direct",
  "vpn_local_port": null
}
```

- Khi profile đang dừng: `status = "Stopped"`, `pid = null`, `ram_bytes = 0`, `process_count = 0`, `remote_debugging_port = null`, `ws_endpoint = null`, `proxy_local_port = null`, `vpn_local_port = null`, `over_memory_limit = false`.
- Trên `POST /api/v1/profiles`, `PUT /api/v1/profiles/{id}`, `GET /api/v1/profiles*`, `POST /api/v1/profiles/{id}/start`, và `GET /api/v1/profiles/{id}/status`, hỗ trợ thêm:
  - `network_mode`: `"direct"` | `"proxy"` | `"vpn"` (mặc định tự suy ra từ `proxy_id` / `vpn_profile_id` hoặc `"direct"`).
  - `vpn_profile_id`: GUID của bản ghi trong `/api/v1/vpns` (bắt buộc khi `network_mode = "vpn"`).
  - `vpn_local_port`: cổng inbound cục bộ `127.0.0.1:<port>` do `sing-box` mở khi profile chạy chế độ VPN.
  - Khi VPN Kill-Switch chặn mở trình duyệt, API trả HTTP **`502 Bad Gateway`** kèm `{ "error": "vpn_unreachable", "error_code": "vpn_unreachable", "message": "..." }`.

---

## 2B. Nhóm API Kho VPN (`/api/v1/vpns/*`)

Mọi phản hồi từ `/api/v1/vpns/*` và `/api/v1/vpns/providers*` **chỉ trả metadata an toàn** (tuyệt đối không lộ `raw_config_or_uri`, private key, UUID, password, `subscription_url` hay `api_key_or_token`). Dữ liệu nhạy cảm được mã hóa bằng `ISecretProtector` (`enc:v1:`) khi lưu SQLite.

| Method | Path | Mô tả |
| :--- | :--- | :--- |
| `GET` | `/api/v1/vpns` | Liệt kê Kho VPN (`id`, `name`, `protocol`, `server_address`, `server_port`, `country_code`, `timezone`, `locale`, `last_checked_ip`, `latency_ms`, `status`, `notes`, `usage_count`) |
| `GET` | `/api/v1/vpns/templates` | Liệt kê 6 mẫu cấu hình VPN chuẩn cho đủ 5 giao thức (`id`, `name`, `protocol`, `description`, `content`) |
| `POST` | `/api/v1/vpns` | Tạo 1 VPN từ `{ "name"?, "raw_config_or_uri", "notes"? }` (hỗ trợ WireGuard `.conf`, `vless://`, `vmess://`, `trojan://`, `ss://`) |
| `POST` | `/api/v1/vpns/import` | Nhập hàng loạt nhiều dòng URI hoặc nội dung `.conf` qua `{ "content", "fallback_name"?, "notes"? }`, trả `{ "imported": [...], "errors": [...] }` |
| `POST` | `/api/v1/vpns/auto-provision` | Tự tạo VPN 1 chạm qua nhà cung cấp (`{ "provider": "cloudflare_warp", "name"?, "license_key"?, "check_live"? }`), trả HTTP `201` (hoặc `502` mã `vpn_provision_failed`) |
| `POST` | `/api/v1/vpns/auto-configure` | Tự cấu hình VPN 1 chạm (`{ "prefer_existing_live"?, "run_live_check"? }`): ưu tiên VPN `Live` ít dùng nhất, fallback tạo mới Cloudflare WARP |
| `GET` | `/api/v1/vpns/providers` | Liệt kê nhà cung cấp VPN (**metadata-only**: `has_subscription_url`, `has_api_key_or_token`, `auto_sync_enabled`, `last_synced_at_utc`, `last_sync_status`, `synced_count`) |
| `POST` | `/api/v1/vpns/providers` | Tạo nhà cung cấp VPN (`{ "name", "provider_type", "subscription_url"?, "api_key_or_token"?, "auto_sync_enabled"? }`) |
| `DELETE` | `/api/v1/vpns/providers/{id}` | Xóa nhà cung cấp VPN (query `?delete_vpns=true\|false`, mặc định `false`: gỡ liên kết `ProviderId = NULL` và giữ an toàn VPN đang chạy) |
| `POST` | `/api/v1/vpns/providers/{id}/sync` | Đồng bộ ngay nhà cung cấp (`SubscriptionUrl` Base64/plaintext chống trùng theo `ExternalId`, `CloudflareWarp`, hoặc `Mullvad`) |
| `PUT` | `/api/v1/vpns/{id}` | Cập nhật `name`, `notes`, và/hoặc `raw_config_or_uri` |
| `DELETE` | `/api/v1/vpns/{id}` | Xóa cấu hình VPN (`409` mã `vpn_in_use` nếu đang có profile chạy dùng nó; ngược lại tự chuyển các profile gắn nó về `direct` và `vpn_profile_id = null`) |
| `POST` | `/api/v1/vpns/{id}/check` | Bật tunnel userspace `sing-box` tạm để kiểm tra Live, độ trễ & GeoIP rồi tự dọn sạch |

---

## 2C. Nhóm API Cập nhật Hệ thống (`/api/v1/system/update/*`)

Tự động tuân thủ middleware xác thực `X-API-Key` (khi bật `api.require_auth`).

| Method | Path | Query Params | Mô tả |
| :--- | :--- | :--- | :--- |
| `GET` | `/api/v1/system/update/check` | `ignore_skipped=true\|false` | Kiểm tra phiên bản mới từ `update.feed_url` (GitHub Releases API), tự chọn gói phù hợp HĐH hiện tại, trích mã `expected_sha256` từ `SHA256SUMS.txt` và trả về `current_version`, `latest_version`, `is_update_available`, `is_skipped`, `release_notes`, `asset_name`, `asset_size_bytes`, `package_kind`, `checked_at_utc`. Trả `502` nếu lỗi mạng/rate-limit, `503` nếu dịch vụ cập nhật chưa cấu hình. |
| `POST` | `/api/v1/system/update/download` | — | Tải gói cập nhật mới nhất về `<LocalApplicationData>/ManagerProfile/updates/<version>/` kèm xác minh **`SHA-256`** streaming; trả về `version`, `asset_name`, `downloaded_file_path`, `verified_sha256`, `asset_size_bytes`, `package_kind`. Trả `404` (`no_update_available` / `update_asset_not_found`) nếu đang mới nhất hoặc thiếu gói phù hợp, `502` (`update_download_failed`) nếu lỗi tải hoặc sai mã SHA-256. |

---

## 3. Nhóm API Box Cloud Phone (`/api/v1/phones/*`)

### 3.1 Bảng tổng hợp Endpoint

| Method | Path | Query Params | Mô tả |
| :--- | :--- | :--- | :--- |
| `GET` | `/api/v1/phones/providers` | — | Danh sách nhà cung cấp Cloud Phone & năng lực (`capabilities`) |
| `GET` | `/api/v1/phones/app-catalog` | — | Danh mục ứng dụng Android cài lần đầu (Bootstrap Apps) |
| `GET` | `/api/v1/phones` | `os` / `osType` / `os_type`, `providerId` / `provider_id`, `groupId` / `group_id`, `status`, `search` | Liệt kê các Cloud Phone |
| `GET` | `/api/v1/phones/{id}` | — | Chi tiết một Cloud Phone (gồm `device_spec`, `ram_mode`, `bootstrap_apps`) |
| `POST` | `/api/v1/phones` | — | Tạo Cloud Phone mới (Android / iOS) |
| `PUT` | `/api/v1/phones/{id}` | — | Cập nhật cấu hình Cloud Phone |
| `DELETE` | `/api/v1/phones/{id}` | `force=true\|false` | Xóa Cloud Phone và thư mục dữ liệu `phones/<id>/` |
| `POST` | `/api/v1/phones/{id}/start` | — | Khởi động máy (tự chạy bootstrap apps chưa cài nếu có) |
| `POST` | `/api/v1/phones/{id}/stop` | — | Đóng `scrcpy` (nếu mở), dừng máy/container và giải phóng proxy bridge |
| `POST` | `/api/v1/phones/{id}/reboot` | — | Khởi động lại máy đang chạy |
| `GET` | `/api/v1/phones/{id}/status` | — | Trạng thái phiên, `control_endpoint` và `telemetry` realtime |
| `GET` | `/api/v1/phones/{id}/apps` | — | Danh sách ứng dụng đã cài trên máy |
| `POST` | `/api/v1/phones/{id}/apps/install` | — | Cài đặt ứng dụng (bắt buộc `source_path` file `.apk`/`.xapk`/`.apkm` trên `RedroidDocker`) |
| `POST` | `/api/v1/phones/{id}/input` | — | Gửi thao tác `Tap`, `Swipe`, `Text`, `KeyEvent` |
| `GET` | `/api/v1/phones/{id}/screenshot` | — | Chụp màn hình hiện tại, trả về binary **`image/png`** |

### 3.2 Giá trị Enum hợp lệ (Cloud Phone)

| Enum | Giá trị hợp lệ |
| :--- | :--- |
| `PhoneOsType` | `Android`, `iOS` |
| `PhoneOsSupport` | `Android`, `iOS`, `Both` |
| `PhoneStatus` | `Stopped`, `Booting`, `Running`, `Rebooting`, `Error` |
| `PhoneProviderType` | `Simulated`, `LocalAdbBox`, `LocalIosBox`, `CloudApi`, `CustomHttp`, `RedroidDocker` |
| `PhoneRamOptimizationMode` | `Standard`, `Balanced`, `UltraLowRam` |
| `PhoneInputCommandType` | `Tap`, `Swipe`, `Text`, `KeyEvent` |
| `PhoneKeyEvent` | `Home`, `Back`, `Recents`, `Power`, `VolumeUp`, `VolumeDown`, `Rotate` |
| `PhoneScreenOrientation` | `Portrait`, `Landscape` |

GUID cố định của 6 provider tích hợp sẵn (`BuiltInPhoneProviders`):

| Provider | GUID cố định | `ProviderType` | `SupportedOs` | Trạng thái mặc định |
| :--- | :--- | :--- | :--- | :--- |
| Simulated (Giả lập cục bộ) | `11111111-1111-4111-8111-111111111101` | `Simulated` | `Both` | Bật (`is_enabled: true`) |
| Local ADB Box (Giai đoạn 2) | `11111111-1111-4111-8111-111111111102` | `LocalAdbBox` | `Android` | Tắt (`is_enabled: false`) |
| Local iOS Box (Giai đoạn 2) | `11111111-1111-4111-8111-111111111103` | `LocalIosBox` | `iOS` | Tắt (`is_enabled: false`) |
| Cloud Phone API (Giai đoạn 2) | `11111111-1111-4111-8111-111111111104` | `CloudApi` | `Both` | Tắt (`is_enabled: false`) |
| Custom HTTP Provider (Giai đoạn 2) | `11111111-1111-4111-8111-111111111105` | `CustomHttp` | `Both` | Tắt (`is_enabled: false`) |
| Android Docker (Redroid) | `11111111-1111-4111-8111-111111111106` | `RedroidDocker` | `Android` | Bật (`is_enabled: true`) |

### 3.3 Chi tiết từng Endpoint Cloud Phone

#### `GET /api/v1/phones/providers`

**Response (`200 OK`):** Mảng `PhoneProviderResponse`:
```json
[
  {
    "id": "11111111-1111-4111-8111-111111111106",
    "name": "Android Docker (Redroid)",
    "provider_type": "RedroidDocker",
    "supported_os": "Android",
    "base_url": "docker://local",
    "is_built_in": true,
    "is_enabled": true,
    "capabilities": {
      "supports_android": true,
      "supports_ios": false,
      "supports_proxy_injection": true,
      "supports_hardware_spoofing": true,
      "supports_app_install": true,
      "supports_screen_stream": true,
      "supports_input_control": true,
      "supports_file_transfer": true
    },
    "created_at_utc": "2026-12-28T01:00:00+00:00",
    "updated_at_utc": "2026-12-28T01:00:00+00:00"
  }
]
```

#### `GET /api/v1/phones/app-catalog`

Trả về danh mục ứng dụng cài lần đầu (mặc định 11 ứng dụng trong `PhoneAppCatalogService`, hỗ trợ ghi đè JSON qua `AppSettings` key `phones.app_catalog_override`).

**Response (`200 OK` — trích mẫu 1 phần tử):**
```json
[
  {
    "app_id": "cromite",
    "package_id": "org.cromite.cromite",
    "display_name": "Cromite (Chromium x86_64)",
    "category": "Browser",
    "requires_arm_translation": false,
    "versions": [
      {
        "version_name": "latest",
        "version_code": 1,
        "abi": "x86_64",
        "download_url": "https://github.com/uazo/cromite/releases/latest/download/x64_ChromePublic.apk",
        "sha256": null,
        "release_date": "Latest",
        "size_mb": 132.0,
        "supports_direct_download": true,
        "has_direct_url": true,
        "display_label": "latest (x86_64, 132 MB)"
      }
    ],
    "supports_direct_download": true,
    "source_note": "Khuyên dùng thay Chrome trên Redroid x86_64 — tải trực tiếp từ GitHub Releases."
  }
]
```

#### `POST /api/v1/phones`

- Body có thể để trống (mặc định `os_type = "Android"`, `provider_id = SimulatedId`, `ram_mode = "Balanced"`, tên tự sinh bằng UUID v4).

**Request mẫu:**
```json
{
  "name": "Android-Redroid-01",
  "os_type": "Android",
  "provider_id": "11111111-1111-4111-8111-111111111106",
  "proxy_id": null,
  "group_id": null,
  "seed": 4242,
  "preferred_brand": "Samsung",
  "timezone": "Asia/Ho_Chi_Minh",
  "locale": "vi-VN",
  "ram_mode": "Balanced",
  "bootstrap_apps": [
    {
      "app_id": "fdroid",
      "package_id": "org.fdroid.fdroid",
      "display_name": "F-Droid",
      "version_name": "latest",
      "version_code": 1022050,
      "download_url": "https://f-droid.org/F-Droid.apk",
      "local_apk_path": null
    }
  ],
  "notes": "Thiết bị thử nghiệm"
}
```

**Response (`201 Created` — `PhoneProfileResponse`):**
```json
{
  "id": "9f2b1c4e-7a10-4b22-91cd-223344556677",
  "name": "Android-Redroid-01",
  "os_type": "Android",
  "provider_id": "11111111-1111-4111-8111-111111111106",
  "remote_device_id": null,
  "group_id": null,
  "proxy_id": null,
  "tag_ids": [],
  "notes": "Thiết bị thử nghiệm",
  "data_directory": "/home/user/.local/share/ManagerProfile/profiles/phones/9f2b1c4e-7a10-4b22-91cd-223344556677",
  "device_spec": {
    "seed": 4242,
    "os_type": "Android",
    "os_version": "14",
    "brand": "Samsung",
    "model": "SM-S921B",
    "device_name": "Galaxy S24",
    "chipset": "Exynos 2400",
    "gpu_renderer": "Xclipse 940",
    "ram_gb": 8,
    "storage_gb": 256,
    "screen_width": 1080,
    "screen_height": 2340,
    "density_dpi": 416,
    "scale_factor": 2.6,
    "wifi_mac": "02:1A:2B:3C:4D:5E",
    "bluetooth_mac": "02:1A:2B:3C:4D:5F",
    "carrier_name": "Viettel",
    "mcc": "452",
    "mnc": "04",
    "latitude": 10.8231,
    "longitude": 106.6297,
    "timezone": "Asia/Ho_Chi_Minh",
    "locale": "vi-VN",
    "language": "vi",
    "imei": "35...",
    "android_id": "...",
    "build_fingerprint": "...",
    "serial_number": "...",
    "security_patch": "2024-...",
    "udid": null,
    "idfa": null,
    "idfv": null,
    "model_identifier": null,
    "ios_serial_number": null
  },
  "status": "Stopped",
  "created_at_utc": "2026-12-28T02:15:00+00:00",
  "updated_at_utc": "2026-12-28T02:15:00+00:00",
  "last_started_at_utc": null,
  "ram_mode": "Balanced",
  "bootstrap_apps": [
    {
      "app_id": "fdroid",
      "package_id": "org.fdroid.fdroid",
      "display_name": "F-Droid",
      "version_name": "latest",
      "version_code": 1022050,
      "download_url": "https://f-droid.org/F-Droid.apk",
      "local_apk_path": null
    }
  ],
  "installed_bootstrap_apps": [],
  "network_mode": "vpn",
  "vpn_profile_id": "11111111-2222-3333-4444-555555555555",
  "use_simulated_sim": false
}
```

#### `PUT /api/v1/phones/{id}`

- Cho phép cập nhật `name`, `provider_id`, `group_id`, `proxy_id`, `network_mode` (`"direct"` | `"proxy"` | `"vpn"`), `vpn_profile_id`, `use_simulated_sim` (mặc định `false` khi tạo mới), `remote_device_id`, `tag_ids`, `notes`, `device_spec`, `ram_mode`, `bootstrap_apps`.
- Khi `network_mode` là `"vpn"`, bắt buộc cung cấp `vpn_profile_id` hợp lệ từ Kho VPN (`400 validation_error` nếu thiếu).
- Truyền GUID rỗng `00000000-0000-0000-0000-000000000000` cho `group_id`, `proxy_id`, hoặc `vpn_profile_id` để gỡ liên kết.
- **Response:** `200 OK` (`PhoneProfileResponse`).

#### `DELETE /api/v1/phones/{id}?force=true`

- Xóa bản ghi DB và thư mục dữ liệu `phones/<id>/`. Nếu đang chạy và thiếu `force=true`, trả `409 phone_running`.
- **Response:** `204 No Content`.

#### `POST /api/v1/phones/{id}/start`

- Khởi động thiết bị. Sau khi máy lên `Running`, `PhoneManagerService` tự chạy cài các `bootstrap_apps` chưa có trong `installed_bootstrap_apps` (1 app lỗi **không** làm hủy phiên thiết bị).
- **Response (`200 OK` — `PhoneLifecycleResponse`):**
```json
{
  "phone_id": "9f2b1c4e-7a10-4b22-91cd-223344556677",
  "provider_type": "RedroidDocker",
  "status": "Running",
  "control_endpoint": "adb://127.0.0.1:15555",
  "proxy_local_port": 51234,
  "started_at_utc": "2026-12-28T02:16:12+00:00"
}
```
- **Lưu ý `control_endpoint`:**
  - `RedroidDocker`: `adb://127.0.0.1:<port>` (cấp trong dải `15555–15655`).
  - `Simulated`: `sim://127.0.0.1/<phone_id>`.
- **Mã lỗi thường gặp:** `404`, `409` (`phone_already_running`), `501` (`provider_not_supported`), `502` (`vpn_unreachable` — Kill-Switch chặn mở máy khi VPN lỗi/chết), `503` (`vpn_binary_missing` — thiếu lõi `sing-box`).

#### `POST /api/v1/phones/{id}/stop`

**Response (`200 OK` — `PhoneStopResponse`):**
```json
{
  "phone_id": "9f2b1c4e-7a10-4b22-91cd-223344556677",
  "stopped": true,
  "status": "Stopped"
}
```

#### `POST /api/v1/phones/{id}/reboot`

- Trả về `PhoneLifecycleResponse` (`200 OK`). Trả `409 phone_not_running` nếu thiết bị chưa được khởi động.

#### `GET /api/v1/phones/{id}/status`

**Response (`200 OK` — `PhoneStatusResponse`):**
```json
{
  "phone_id": "9f2b1c4e-7a10-4b22-91cd-223344556677",
  "status": "Running",
  "control_endpoint": "adb://127.0.0.1:15555",
  "proxy_local_port": null,
  "started_at_utc": "2026-12-28T02:16:12+00:00",
  "telemetry": {
    "cpu_percent": 14.2,
    "ram_used_mb": 642,
    "ram_total_mb": 1536,
    "battery_percent": 100,
    "is_charging": true,
    "network_type": "WiFi/ETH",
    "signal_strength": 5,
    "uptime_seconds": 120
  }
}
```

#### `GET /api/v1/phones/{id}/apps`

**Response (`200 OK`):** Mảng `InstalledPhoneApp`:
```json
[
  {
    "package_id": "org.fdroid.fdroid",
    "display_name": "fdroid",
    "version": "installed",
    "is_system_app": false,
    "installed_at_utc": "2026-12-28T02:18:00+00:00"
  }
]
```

#### `POST /api/v1/phones/{id}/apps/install`

- Bắt buộc `package_id` và `display_name`. `version` mặc định `"1.0.0"`.
- Với `RedroidDocker`, **`source_path` là bắt buộc** và phải trỏ tới file `.apk`, `.xapk` hoặc `.apkm` tồn tại trên máy chạy API (tự động hỗ trợ split APK bằng `pm install-create` / `install-write` / `install-commit`).

**Request mẫu:**
```json
{
  "package_id": "org.fdroid.fdroid",
  "display_name": "F-Droid",
  "version": "latest",
  "source_path": "/home/user/Downloads/F-Droid.apk"
}
```

**Response (`201 Created`):** Object `InstalledPhoneApp` vừa cài (Header `Location: /api/v1/phones/{id}/apps`).

#### `POST /api/v1/phones/{id}/input`

- Gửi 1 lệnh tương tác. Các trường cần thiết tùy `command_type`:
  - `Tap`: cần `x`, `y`.
  - `Swipe`: cần `x`, `y`, `end_x`, `end_y` (tùy chọn `duration_ms`, mặc định `300`, giới hạn `50–5000` trên Redroid).
  - `Text`: cần `text` khác rỗng (trên Redroid tự escape khoảng trắng thành `%s` và ký tự shell đặc biệt).
  - `KeyEvent`: cần `key_event` (`Home`, `Back`, `Recents`, `Power`, `VolumeUp`, `VolumeDown`, `Rotate`).

**Request mẫu (`Tap` / `Text` / `KeyEvent`):**
```json
{ "command_type": "Tap", "x": 360, "y": 640 }
```
```json
{ "command_type": "Swipe", "x": 360, "y": 1000, "end_x": 360, "end_y": 300, "duration_ms": 350 }
```
```json
{ "command_type": "Text", "text": "hello manager profile" }
```
```json
{ "command_type": "KeyEvent", "key_event": "Home" }
```

**Response (`200 OK` — `PhoneInputAckResponse`):**
```json
{
  "phone_id": "9f2b1c4e-7a10-4b22-91cd-223344556677",
  "accepted": true,
  "command_type": "Tap"
}
```

#### `GET /api/v1/phones/{id}/screenshot`

- Trả về trực tiếp dữ liệu nhị phân ảnh PNG với `Content-Type: image/png` (`200 OK`).
- Trên `RedroidDocker`, thực thi `docker exec <container> screencap -p` và xác minh magic bytes PNG; trên `Simulated`, sinh PNG bằng `PurePngRenderer`.

---

## 4. Kịch bản Tích hợp Thực chiến

### 4.1 Python + Playwright (Antidetect Browser qua CDP)

Cài đặt: `pip install requests playwright && playwright install-deps` *(không cần tải trình duyệt của Playwright vì nối trực tiếp vào `ws_endpoint` do `ManagerProfile` quản lý)*.

```python
import os
import requests
from playwright.sync_api import sync_playwright

API_BASE = os.environ.get("MANAGER_PROFILE_API_URL", "http://127.0.0.1:19995")
API_KEY = os.environ.get("MP_API_KEY", "")

HEADERS = {"Content-Type": "application/json"}
if API_KEY:
    HEADERS["X-API-Key"] = API_KEY


def main():
    # 1. Tạo profile mới (hoặc thay bằng profile_id có sẵn)
    create_resp = requests.post(
        f"{API_BASE}/api/v1/profiles",
        headers=HEADERS,
        json={
            "name": "pw-python-demo",
            "browser_engine": "Chrome",
            "resource_limits": {
                "ram_optimization_mode": "Balanced",
                "auto_purge_enabled": True,
                "auto_purge_interval_seconds": 90,
            },
        },
        timeout=30,
    )
    create_resp.raise_for_status()
    profile_id = create_resp.json()["id"]

    # 2. Mở profile qua REST API
    start_resp = requests.post(
        f"{API_BASE}/api/v1/profiles/{profile_id}/start",
        headers=HEADERS,
        json={"headless": False},
        timeout=60,
    )
    start_resp.raise_for_status()
    start_data = start_resp.json()
    ws_endpoint = start_data["ws_endpoint"]
    print(f"Started PID={start_data['pid']} CDP={ws_endpoint}")

    try:
        # 3. Nối Playwright vào trình duyệt đang chạy qua CDP
        with sync_playwright() as p:
            browser = p.chromium.connect_over_cdp(ws_endpoint)
            context = browser.contexts[0] if browser.contexts else browser.new_context()
            page = context.pages[0] if context.pages else context.new_page()
            page.goto("https://example.com", wait_until="domcontentloaded")
            print("Title:", page.title())
            browser.close()
    finally:
        # 4. Luôn gọi /stop để flush cookie/SQLite của Chrome sạch sẽ và giải phóng port + proxy bridge
        stop_resp = requests.post(
            f"{API_BASE}/api/v1/profiles/{profile_id}/stop",
            headers=HEADERS,
            timeout=30,
        )
        print("Stop:", stop_resp.status_code, stop_resp.text)


if __name__ == "__main__":
    main()
```

### 4.2 Node.js + Playwright / Puppeteer (CDP)

Cài đặt: `npm install playwright-core` *(hoặc `puppeteer-core`)*.

```javascript
import { chromium } from "playwright-core";
// Hoặc với Puppeteer:
// import puppeteer from "puppeteer-core";

const API_BASE = process.env.MANAGER_PROFILE_API_URL || "http://127.0.0.1:19995";
const API_KEY = process.env.MP_API_KEY || "";

const headers = {
  "Content-Type": "application/json",
  ...(API_KEY ? { "X-API-Key": API_KEY } : {}),
};

async function run(profileId) {
  const startRes = await fetch(`${API_BASE}/api/v1/profiles/${profileId}/start`, {
    method: "POST",
    headers,
    body: JSON.stringify({ headless: false }),
  });
  if (!startRes.ok) {
    throw new Error(`Start failed (${startRes.status}): ${await startRes.text()}`);
  }

  const { ws_endpoint: wsEndpoint, pid } = await startRes.json();
  console.log(`Profile started PID=${pid}, CDP=${wsEndpoint}`);

  try {
    // Playwright
    const browser = await chromium.connectOverCDP(wsEndpoint);
    const context = browser.contexts()[0] ?? (await browser.newContext());
    const page = context.pages()[0] ?? (await context.newPage());
    await page.goto("https://example.com", { waitUntil: "domcontentloaded" });
    console.log("Title:", await page.title());
    await browser.close();

    // Tương đương với Puppeteer:
    // const browser = await puppeteer.connect({ browserWSEndpoint: wsEndpoint });
    // const page = (await browser.pages())[0] ?? await browser.newPage();
    // await page.goto("https://example.com");
    // await browser.disconnect();
  } finally {
    const stopRes = await fetch(`${API_BASE}/api/v1/profiles/${profileId}/stop`, {
      method: "POST",
      headers,
    });
    console.log("Stop:", stopRes.status, await stopRes.text());
  }
}

const profileId = process.argv[2];
if (!profileId) {
  console.error("Usage: node run.mjs <profile_id>");
  process.exit(1);
}
await run(profileId);
```

### 4.3 Python + REST Input / Screenshot / ADB TCP (Box Cloud Phone)

Ví dụ này mở một Cloud Phone (dùng `Simulated` hoặc `RedroidDocker`), gửi thao tác qua REST API, lưu ảnh PNG, và nếu `control_endpoint` có tiền tố `adb://` thì nối thêm ADB TCP (phục vụ kiểm thử hoặc Appium `appium:udid`).

```python
import os
import subprocess
import requests

API_BASE = os.environ.get("MANAGER_PROFILE_API_URL", "http://127.0.0.1:19995")
API_KEY = os.environ.get("MP_API_KEY", "")
HEADERS = {"Content-Type": "application/json"}
if API_KEY:
    HEADERS["X-API-Key"] = API_KEY

# Thay bằng RedroidDockerId nếu máy host đã sẵn sàng Docker + binder
PROVIDER_ID = "11111111-1111-4111-8111-111111111101"  # Simulated


def main():
    phone_resp = requests.post(
        f"{API_BASE}/api/v1/phones",
        headers=HEADERS,
        json={
            "name": "phone-api-demo",
            "os_type": "Android",
            "provider_id": PROVIDER_ID,
            "ram_mode": "Balanced",
        },
        timeout=30,
    )
    phone_resp.raise_for_status()
    phone_id = phone_resp.json()["id"]

    start_resp = requests.post(
        f"{API_BASE}/api/v1/phones/{phone_id}/start",
        headers=HEADERS,
        timeout=120,
    )
    start_resp.raise_for_status()
    endpoint = start_resp.json()["control_endpoint"]
    print("Control endpoint:", endpoint)

    try:
        # Gửi thao tác qua REST API (hoạt động cho cả Simulated & RedroidDocker)
        requests.post(
            f"{API_BASE}/api/v1/phones/{phone_id}/input",
            headers=HEADERS,
            json={"command_type": "KeyEvent", "key_event": "Home"},
            timeout=15,
        ).raise_for_status()

        requests.post(
            f"{API_BASE}/api/v1/phones/{phone_id}/input",
            headers=HEADERS,
            json={"command_type": "Tap", "x": 360, "y": 640},
            timeout=15,
        ).raise_for_status()

        # Chụp màn hình trả về image/png
        png_resp = requests.get(f"{API_BASE}/api/v1/phones/{phone_id}/screenshot", headers=HEADERS, timeout=15)
        png_resp.raise_for_status()
        with open("phone_screen.png", "wb") as f:
            f.write(png_resp.content)
        print("Saved phone_screen.png:", len(png_resp.content), "bytes")

        # Nối ADB TCP trực tiếp (chỉ khi chạy RedroidDocker)
        if endpoint.startswith("adb://"):
            adb_target = endpoint.removeprefix("adb://")
            subprocess.run(["adb", "connect", adb_target], check=True)
            print("ADB connected to", adb_target)
            # Với Appium UiAutomator2:
            # capabilities = {"platformName": "Android", "appium:automationName": "UiAutomator2", "appium:udid": adb_target}
    finally:
        requests.post(f"{API_BASE}/api/v1/phones/{phone_id}/stop", headers=HEADERS, timeout=30)


if __name__ == "__main__":
    main()
```

---

## 5. Ghi chú sử dụng với Remote Node (`ManagerProfile.Node`)

Khi gọi API tới VPS Linux chạy `ManagerProfile.Node`, truyền đầy đủ header `X-API-Key` và có thể tham khảo các tham số dòng lệnh / biến môi trường trong `src/ManagerProfile.Node/Program.cs`:

| Cờ CLI | Biến môi trường | Mặc định |
| :--- | :--- | :--- |
| `--host <ip>` | `MP_HOST` | `127.0.0.1` |
| `--port <port>` | `MP_PORT` | `19995` |
| `--api-key <secret>` | `MP_API_KEY` | *(trống)* |
| `--allow-non-loopback` | `MP_ALLOW_NON_LOOPBACK=true` | `false` |
| `--db-path <path>` | `MP_DB_PATH` | `<LocalApplicationData>/ManagerProfile/manager_profile.db` |
| `--profiles-dir <path>` | `MP_PROFILES_DIR` | `<LocalApplicationData>/ManagerProfile/profiles` |
| `--cores-dir <path>` | `MP_CORES_DIR` | *(đã parse vào `NodeConfig`)* |
| `--headless` / `--no-headless` | `MP_HEADLESS=true\|false` | `true` (`--headless=new`) |
