# Local REST API Reference (`ManagerProfile`)

> **Language:** **English** | [Tiếng Việt](../vi/API_REFERENCE.md)
>
> **Quick Links:** [README.md](../../README.md) · [User Guide](USER_GUIDE.md) · [Maintenance & Troubleshooting](MAINTENANCE_AND_OPS.md) · [Architecture & Development](ARCHITECTURE_AND_DEV.md)

This reference documents the **exact embedded Local REST API** implemented in `src/ManagerProfile.Api/`, `src/ManagerProfile.Core/`, and `src/ManagerProfile.Node/`. Use it to automate **Antidetect Browser** profiles and **Box Cloud Phone** devices from Python, Node.js, Playwright, Puppeteer, ADB/Appium, or AI agents.

---

## 1. Connection Overview & Conventions

### 1.1 Default Address & Port Configuration

| Setting | Value / Key | Source Code Behavior |
| :--- | :--- | :--- |
| Default host | `127.0.0.1` | Defined by `LocalApiDefaults.DefaultHost`. Accepts `localhost` (resolved to loopback `127.0.0.1`). |
| Default port | `19995` | Defined by `LocalApiDefaults.DefaultPort`. |
| Default base URL | `http://127.0.0.1:19995` | Hosted in-process by `ManagerProfile.Desktop` or standalone by `ManagerProfile.Node`. |
| `AppSettings` port key | `api.port` | `LocalApiOptions.PortSettingKey`. `LocalApiServer` accepts `0–65535` (`0` requests an ephemeral OS port). The Desktop **Settings** UI enforces **`1024–65535`**. Restart the app after changing the port. |
| Authentication header | `X-API-Key: <secret>` | Loaded from `LocalApiOptions.ApiKey` or `AppSettings` (`api.require_auth='true'` + `api.key`). Toggle, generate, reveal, and copy directly in **Settings (`Cài đặt`)** (takes effect immediately upon Save). Verified in constant time via `CryptographicOperations.FixedTimeEquals` on all `/api/v1/*` routes. |
| Non-loopback binding | `--host 0.0.0.0 --allow-non-loopback --api-key <secret>` | Supported only on `ManagerProfile.Node` (`AllowNonLoopbackHost = true`, `RequireApiKeyForNonLoopback = true`). Starting on a non-loopback address without an API key fails fast. |

> **Loopback-only by default on Desktop:** `AppServices` constructs `LocalApiServer` with `AllowNonLoopbackHost = false`, so the desktop API binds exclusively to loopback (`127.0.0.1` / `localhost`) and is never exposed to the LAN or Internet.

### 1.2 JSON Serialization & Enum Casing

Per `ConfigureSerializer` in `src/ManagerProfile.Api/LocalApiServer.cs`:

- **Property & dictionary naming:** `snake_case` (`JsonNamingPolicy.SnakeCaseLower`). Incoming request deserialization enables `PropertyNameCaseInsensitive = true`.
- **Null fields:** `DefaultIgnoreCondition = JsonIgnoreCondition.Never` (properties with `null` values are still emitted in responses).
- **Enum values:** Default `JsonStringEnumConverter()` is registered, so **enums serialize using their exact C# member names** (e.g., `"Android"`, `"iOS"`, `"Balanced"`, `"PortableChromium"`, `"Tap"`, `"Home"`), not `snake_case`.
- **Exception inside `fingerprint_json`:** A profile's `fingerprint_json` field is a **JSON string** serialized independently by `FingerprintProfile.ToJson()` using `camelCase` keys and `camelCase` enum values (e.g., `"windows"`, `"disableNonProxiedUdp"`). By contrast, `device_spec` in Cloud Phone responses is an **embedded JSON object** serialized by `LocalApiServer.JsonOptions`, so its keys use `snake_case`.

### 1.3 Error Format & HTTP Status Codes

All error responses return `Content-Type: application/json; charset=utf-8` matching `ApiErrorResponse`:

```json
{
  "error": "validation_error",
  "message": "Profile name is required.",
  "details": null
}
```

| HTTP Status | When Returned | Example `error` Codes |
| :--- | :--- | :--- |
| `200 OK` | Successful read, update, start/stop/reboot, input dispatch, or PNG screenshot capture. | — |
| `201 Created` | Resource created (`POST /api/v1/profiles`, `POST /api/v1/phones`, `POST /api/v1/phones/{id}/apps/install`). Includes `Location` header. | — |
| `204 No Content` | Successful deletion (`DELETE`). | — |
| `400 Bad Request` | Malformed JSON, missing required field, invalid GUID or enum, missing foreign key reference, invalid `resource_limits` or `fingerprint_json`, or missing browser core/dependency. | `bad_request`, `invalid_json`, `validation_error`, `invalid_profile_id`, `invalid_phone_id`, `invalid_group_id`, `invalid_proxy_id`, `invalid_browser_core_id`, `invalid_tag_id`, `invalid_extension_id`, `invalid_status`, `invalid_os`, `invalid_provider_id`, `invalid_fingerprint`, `inconsistent_fingerprint`, `invalid_resource_limits`, `browser_dependency_not_ready`, `browser_core_not_found`, `browser_executable_not_found` |
| `401 Unauthorized` | Missing or invalid `X-API-Key` header when `ApiKey` enforcement is enabled. | `unauthorized` |
| `404 Not Found` | Profile or phone GUID does not exist. | `not_found` |
| `409 Conflict` | State conflict (deleting a running item without `?force=true`, changing `browser_engine` while running, starting an already running session, calling apps/input/screenshot while stopped, or APK installation failure). | `profile_running`, `profile_already_running`, `phone_running`, `phone_already_running`, `phone_not_running`, `phone_not_started`, `install_failed` |
| `500 Internal Server Error` | Unhandled server error or browser early exit / launch failure. | `internal_error`, `browser_launch_failed` |
| `501 Not Implemented` | Operation unsupported by the selected provider (e.g., Stage 2 stub providers or launching iOS on `RedroidDocker`). | `provider_not_supported` |
| `502 Bad Gateway` | Proxy/VPN Kill-Switch blocked browser launch (dead/timeout/auth failure), or rotating proxy IP failed. | `proxy_unreachable`, `proxy_rotate_failed`, `vpn_unreachable` |
| `503 Service Unavailable` | Cloud Phone dependencies (`PhoneManager` or `PhoneAppCatalog`), `ProxyChecker`/`VpnProfiles`/`VpnChecker` are not wired, or the `sing-box` binary is missing. | `phone_service_unavailable`, `service_unavailable`, `vpn_binary_missing` |
| `504 Gateway Timeout` | Browser failed to expose its CDP endpoint before timeout (`TimeoutException`). | `browser_launch_timeout` |

### 1.4 Health Check (`GET /api/v1/health`)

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

*(Note: `version` is read from `Assembly.GetExecutingAssembly().GetName().Version?.ToString()`, falling back to `"1.0.0"`.)*

---

## 2. Antidetect Browser API (`/api/v1/profiles/*`)

### 2.1 Endpoint Summary

| Method | Path | Query Parameters | Description |
| :--- | :--- | :--- | :--- |
| `GET` | `/api/v1/health` | — | Server status, version, active browser session count, and listening URL |
| `GET` | `/api/v1/profiles` | `groupId` / `group_id`, `tag` (GUID or name), `status`, `search` | List active profiles (excludes Trash) |
| `GET` | `/api/v1/profiles/trash` | — | List profiles currently in Trash |
| `DELETE` | `/api/v1/profiles/trash` | — | Empty Trash (permanently delete SQLite rows and `user-data-dir` folders) |
| `POST` | `/api/v1/profiles/clean-cache` | — | Bulk clean caches (all stopped active profiles or specified `profile_ids`) |
| `GET` | `/api/v1/profiles/{id}` | — | Get active profile details (`404` if soft-deleted in Trash) |
| `POST` | `/api/v1/profiles` | — | Create a profile (auto-generates fingerprint & `user-data-dir` if omitted) |
| `PUT` | `/api/v1/profiles/{id}` | — | Update profile metadata, proxy, extensions, tags, or `resource_limits` |
| `DELETE` | `/api/v1/profiles/{id}` | `permanent=true\|false`, `force=true\|false` | Defaults to soft delete (keeps `user-data-dir`); pass `?permanent=true` to purge DB and disk |
| `POST` | `/api/v1/profiles/{id}/restore` | — | Restore a profile from Trash (`409` if not currently trashed) |
| `POST` | `/api/v1/profiles/{id}/clean-cache` | — | Safely clean cache folders for one profile (`409` if running) |
| `POST` | `/api/v1/profiles/{id}/start` | — | Prepare dependency (if wired), launch browser, start `LocalProxyBridge` & CDP |
| `POST` | `/api/v1/profiles/{id}/stop` | — | Terminate browser process tree, close proxy bridge, and release debugging port |
| `POST` | `/api/v1/profiles/{id}/rotate-proxy` | — | Call the assigned proxy's `RotateIpUrl` and automatically re-check GeoIP |
| `GET` | `/api/v1/profiles/{id}/status` | — | Live runtime state, `pid`, `ram_bytes`, `process_count`, `over_memory_limit`, `ws_endpoint` |

### 2.2 Valid Enum Values (Browser)

| Enum | Valid Values |
| :--- | :--- |
| `BrowserEngineType` | `Chrome`, `Edge`, `Brave`, `CocCoc`, `PortableChromium` |
| `FingerprintOs` | `Windows`, `MacOS`, `Linux` |
| `ProfileStatus` | `Stopped`, `Starting`, `Running`, `Stopping`, `Error` |
| `ProcessCpuPriority` | `Normal`, `BelowNormal`, `Idle` |
| `RamOptimizationMode` | `Standard`, `Balanced`, `UltraLowRam` |
| `WebRtcPolicy` | `Default`, `DisableNonProxiedUdp`, `ProxyOnly`, `Disabled` |

### 2.3 Endpoint Details

#### `GET /api/v1/profiles`

- Supported query filters:
  - `groupId` (or `group_id`): group GUID.
  - `tag`: tag GUID or tag name (returns `[]` if an unknown tag name is supplied).
  - `status`: any valid `ProfileStatus` value.
  - `search`: case-insensitive match against `name` or `notes`.
- **Response (`200 OK`):** Array of `ProfileResponse` objects (schema below).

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

- **Common errors:** `400` (`invalid_profile_id`), `404` (`not_found`).

#### `POST /api/v1/profiles`

- Requires a JSON body with a non-empty `name`.
- Defaults `browser_engine` to `Chrome` when omitted.
- When `fingerprint_json` is omitted or `"{}"`, `IFingerprintGenerator.Generate(...)` generates a consistent fingerprint using the host OS default and inherits `timezone`/`locale` from the assigned non-`Direct` proxy if present.
- When `fingerprint_json` is supplied, it is validated via `FingerprintConsistencyValidator.Validate(...)`; violations return `400` with `error = "inconsistent_fingerprint"` and a `details` array.
- `startup_urls` entries must be valid `http://` or `https://` URLs.

**Sample Request:**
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
  "notes": "Created via API"
}
```

- **Response:** `201 Created` (`Location: /api/v1/profiles/{id}`) with `ProfileResponse`.
- **Common errors:** `400` (`validation_error`, `invalid_json`, `invalid_group_id`, `invalid_proxy_id`, `invalid_browser_core_id`, `invalid_tag_id`, `invalid_extension_id`, `invalid_fingerprint`, `inconsistent_fingerprint`, `invalid_resource_limits`).

#### `PUT /api/v1/profiles/{id}`

- Updates only non-`null` fields provided in `UpdateProfileRequest`.
- Pass `Guid.Empty` (`"00000000-0000-0000-0000-000000000000"`) for `group_id`, `proxy_id`, or `browser_core_id` to clear the relation to `null`.
- Changing `browser_engine` while the profile is running returns `409 profile_running`.
- **Response:** `200 OK` with `ProfileResponse`.

#### `DELETE /api/v1/profiles/{id}?permanent=true&force=true`

- **Default (`permanent=false`):** soft-deletes the profile into Trash (`deleted_at_utc` set to UTC now) and **preserves** `<profiles_root>/<id>/<engine>/` so cookies/sessions can be restored. Returns `404` if already trashed.
- **Permanent delete (`permanent=true`):** hard-deletes the SQLite row and removes `<profiles_root>/<id>/<engine>/` (works for both active and trashed profiles).
- Returns `409 profile_running` if the profile is active without `?force=true`.
- **Response:** `204 No Content`.

#### `GET /api/v1/profiles/trash`

- Returns an array of `ProfileResponse` objects (including `deleted_at_utc`) for profiles in Trash, ordered newest deleted first.

#### `POST /api/v1/profiles/{id}/restore`

- Restores a soft-deleted profile (`deleted_at_utc = null`).
- **Response:** `200 OK` with `ProfileResponse`. Returns `404` if missing, or `409` (`profile_not_in_trash`) if active.

#### `DELETE /api/v1/profiles/trash`

- Permanently deletes every profile in Trash and removes each corresponding `user-data-dir`.
- **Response (`200 OK` — `EmptyTrashResponse`):**
```json
{
  "deleted_count": 3,
  "deleted_storage_count": 3
}
```

#### `POST /api/v1/profiles/{id}/clean-cache`

- Removes regenerable Chromium cache directories (`Cache`, `Code Cache`, `GPUCache`, `GrShaderCache`, `DawnCache`, `ShaderCache`, `Crashpad`, `Service Worker/CacheStorage`, and stale lock files) using `ProfileArchiveExcludeRules`.
- Strictly preserves `Cookies`, `Local Storage`, `IndexedDB`, `Login Data`, `Bookmarks`, `Preferences`, `Extensions`, and `Service Worker/ScriptCache`.
- Returns **`409 Conflict`** (`error: "profile_running"`) while the profile is running, or `404` if missing/trashed.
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

- Accepts an optional JSON body (`{ "profile_ids": ["..."] }`; omit or leave empty to scan all stopped active profiles).
- Running profiles are safely skipped (`skipped_running_count`).
- **Response:** `200 OK` with `CleanCacheResponse`.

#### `POST /api/v1/profiles/{id}/start`

- Request body is **optional** (may be empty).
- On `ManagerProfile.Node` started with `--headless` (default), `headless` defaults to `true` when omitted by the caller.

**Sample Request:**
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

- `bypass_kill_switch` *(default `false`)*: set `true` to intentionally skip the fail-closed Proxy Kill-Switch check before launching.
- `auto_rotate_before_launch` *(default `false`)*: set `true` to trigger the assigned proxy's `RotateIpUrl` and refresh GeoIP before launching.
- When **Proxy Kill-Switch** is enabled (`proxy.kill_switch_enabled`, default `true`) and the proxy is dead, times out (8s), or fails auth, launch is blocked with **`502 Bad Gateway`** and `error: "proxy_unreachable"`.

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

- `proxy_local_port` is `null` when using a direct connection (no proxy or `ProxyType.Direct`).
- **Common errors:** `400` (`browser_dependency_not_ready`, `browser_core_not_found`, `browser_executable_not_found`, `validation_error`), `404`, `409` (`profile_already_running`), `500` (`browser_launch_failed`), `502` (`proxy_unreachable`), `504` (`browser_launch_timeout`).

#### `POST /api/v1/profiles/{id}/rotate-proxy`

- Sends a direct HTTP GET request to the assigned proxy's `RotateIpUrl` (15s timeout), then runs a live GeoIP check (`ip`, `country_code`, `timezone`, `locale`, `latency_ms`) and persists updated values in SQLite.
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
- **Common errors:** `400` (`invalid_profile_id`, `proxy_not_assigned`, `rotate_url_missing`), `404` (`not_found`, `proxy_not_found`), `502` (`proxy_rotate_failed`), `503` (`service_unavailable`).

#### `POST /api/v1/profiles/{id}/stop`

- Closes the CDP WebSocket, terminates the full browser process tree (Win32 Job Object / POSIX Process Group), stops `LocalProxyBridge`, and releases the debugging port.
- **Response (`200 OK` — `StopProfileResponse`):**
```json
{
  "profile_id": "6eccb392-d9c4-4a56-908e-101f2dfe64ca",
  "stopped": true,
  "status": "Stopped"
}
```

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

- When stopped: `status = "Stopped"`, `pid = null`, `ram_bytes = 0`, `process_count = 0`, `remote_debugging_port = null`, `ws_endpoint = null`, `proxy_local_port = null`, `vpn_local_port = null`, `over_memory_limit = false`.
- `POST /api/v1/profiles`, `PUT /api/v1/profiles/{id}`, `GET /api/v1/profiles*`, `POST /api/v1/profiles/{id}/start`, and `GET /api/v1/profiles/{id}/status` additionally support:
  - `network_mode`: `"direct"` | `"proxy"` | `"vpn"` (auto-inferred from `proxy_id`/`vpn_profile_id` when omitted, otherwise `"direct"`).
  - `vpn_profile_id`: GUID referencing `/api/v1/vpns` (required when `network_mode = "vpn"`).
  - `vpn_local_port`: local `127.0.0.1:<port>` mixed inbound opened by `sing-box` while running in VPN mode.
  - When blocked by the VPN Kill-Switch, `POST /api/v1/profiles/{id}/start` returns HTTP **`502 Bad Gateway`** with `{ "error": "vpn_unreachable", "error_code": "vpn_unreachable", "message": "..." }`.

---

## 2B. VPN Vault API (`/api/v1/vpns/*`)

All `/api/v1/vpns/*` and `/api/v1/vpns/providers*` responses expose **metadata only** and intentionally omit `raw_config_or_uri`, private keys, UUIDs, passwords, `subscription_url`, and `api_key_or_token`. Secrets are encrypted at rest in SQLite via `ISecretProtector` (`enc:v1:`).

| Method | Path | Description |
| :--- | :--- | :--- |
| `GET` | `/api/v1/vpns` | List VPN vault entries (`id`, `name`, `protocol`, `server_address`, `server_port`, `country_code`, `timezone`, `locale`, `last_checked_ip`, `latency_ms`, `status`, `notes`, `usage_count`) |
| `GET` | `/api/v1/vpns/templates` | List 6 built-in valid VPN templates across all 5 protocols (`id`, `name`, `protocol`, `description`, `content`) |
| `POST` | `/api/v1/vpns` | Create one VPN from `{ "name"?, "raw_config_or_uri", "notes"? }` (WireGuard `.conf`, `vless://`, `vmess://`, `trojan://`, `ss://`) |
| `POST` | `/api/v1/vpns/import` | Bulk import multiple URI lines or `.conf` content via `{ "content", "fallback_name"?, "notes"? }`, returning `{ "imported": [...], "errors": [...] }` |
| `POST` | `/api/v1/vpns/auto-provision` | One-click provision via a 3rd-party provider (`{ "provider": "cloudflare_warp", "name"?, "license_key"?, "check_live"? }`), returning HTTP `201` (or `502` `vpn_provision_failed`) |
| `POST` | `/api/v1/vpns/auto-configure` | One-click auto-configure (`{ "prefer_existing_live"?, "run_live_check"? }`): picks least-used `Live` VPN or falls back to provisioning Cloudflare WARP |
| `GET` | `/api/v1/vpns/providers` | List VPN providers (**metadata-only**: `has_subscription_url`, `has_api_key_or_token`, `auto_sync_enabled`, `last_synced_at_utc`, `last_sync_status`, `synced_count`) |
| `POST` | `/api/v1/vpns/providers` | Create a VPN provider (`{ "name", "provider_type", "subscription_url"?, "api_key_or_token"?, "auto_sync_enabled"? }`) |
| `DELETE` | `/api/v1/vpns/providers/{id}` | Delete a VPN provider (optional `?delete_vpns=true\|false`, default `false`: unlinks `ProviderId = NULL` and preserves VPNs in active use) |
| `POST` | `/api/v1/vpns/providers/{id}/sync` | Sync a provider immediately (`SubscriptionUrl` Base64/plaintext with `ExternalId` dedupe, `CloudflareWarp`, or `Mullvad`) |
| `PUT` | `/api/v1/vpns/{id}` | Update `name`, `notes`, and/or `raw_config_or_uri` |
| `DELETE` | `/api/v1/vpns/{id}` | Delete a VPN entry (`409` `vpn_in_use` if actively used by a running profile; otherwise resets referencing profiles to `direct` and `vpn_profile_id = null`) |
| `POST` | `/api/v1/vpns/{id}/check` | Launch a temporary userspace `sing-box` tunnel to verify live connectivity, latency, and GeoIP, then clean up automatically |

---

## 2C. System Auto-Update API (`/api/v1/system/update/*`)

Protected automatically by `X-API-Key` middleware whenever `api.require_auth` is enabled.

| Method | Path | Query Parameters | Description |
| :--- | :--- | :--- | :--- |
| `GET` | `/api/v1/system/update/check` | `ignore_skipped=true\|false` | Checks `update.feed_url` (GitHub Releases API), selects the platform-matching package, parses `expected_sha256` from `SHA256SUMS.txt`, and returns `current_version`, `latest_version`, `is_update_available`, `is_skipped`, `release_notes`, `asset_name`, `asset_size_bytes`, `package_kind`, and `checked_at_utc`. Returns `502` on network/rate-limit failure or `503` if the updater is unavailable. |
| `POST` | `/api/v1/system/update/download` | — | Streams the latest update package to `<LocalApplicationData>/ManagerProfile/updates/<version>/` with **`SHA-256`** verification and returns `version`, `asset_name`, `downloaded_file_path`, `verified_sha256`, `asset_size_bytes`, and `package_kind`. Returns `404` (`no_update_available` / `update_asset_not_found`) when already up to date or no asset matches, or `502` (`update_download_failed`) on download/checksum failure. |

---

## 3. Box Cloud Phone API (`/api/v1/phones/*`)

### 3.1 Endpoint Summary

| Method | Path | Query Parameters | Description |
| :--- | :--- | :--- | :--- |
| `GET` | `/api/v1/phones/providers` | — | List phone providers and capability flags (`capabilities`) |
| `GET` | `/api/v1/phones/app-catalog` | — | Retrieve the Android bootstrap app catalog |
| `GET` | `/api/v1/phones` | `os` / `osType` / `os_type`, `providerId` / `provider_id`, `groupId` / `group_id`, `status`, `search` | List Cloud Phone profiles |
| `GET` | `/api/v1/phones/{id}` | — | Retrieve phone details (including `device_spec`, `ram_mode`, `bootstrap_apps`) |
| `POST` | `/api/v1/phones` | — | Create a Cloud Phone profile (Android / iOS) |
| `PUT` | `/api/v1/phones/{id}` | — | Update phone profile configuration |
| `DELETE` | `/api/v1/phones/{id}` | `force=true\|false` | Delete phone profile and `phones/<id>/` directory |
| `POST` | `/api/v1/phones/{id}/start` | — | Boot device and install any pending `bootstrap_apps` |
| `POST` | `/api/v1/phones/{id}/stop` | — | Close `scrcpy` (if open), stop device/container, and release proxy bridge |
| `POST` | `/api/v1/phones/{id}/reboot` | — | Reboot a running device |
| `GET` | `/api/v1/phones/{id}/status` | — | Runtime session, `control_endpoint`, and live `telemetry` |
| `GET` | `/api/v1/phones/{id}/apps` | — | List installed apps |
| `POST` | `/api/v1/phones/{id}/apps/install` | — | Install an app (`source_path` `.apk`/`.xapk`/`.apkm` required for `RedroidDocker`) |
| `POST` | `/api/v1/phones/{id}/input` | — | Dispatch `Tap`, `Swipe`, `Text`, or `KeyEvent` |
| `GET` | `/api/v1/phones/{id}/screenshot` | — | Capture current screen as binary **`image/png`** |

### 3.2 Valid Enum Values & Built-in Provider GUIDs

| Enum | Valid Values |
| :--- | :--- |
| `PhoneOsType` | `Android`, `iOS` |
| `PhoneOsSupport` | `Android`, `iOS`, `Both` |
| `PhoneStatus` | `Stopped`, `Booting`, `Running`, `Rebooting`, `Error` |
| `PhoneProviderType` | `Simulated`, `LocalAdbBox`, `LocalIosBox`, `CloudApi`, `CustomHttp`, `RedroidDocker` |
| `PhoneRamOptimizationMode` | `Standard`, `Balanced`, `UltraLowRam` |
| `PhoneInputCommandType` | `Tap`, `Swipe`, `Text`, `KeyEvent` |
| `PhoneKeyEvent` | `Home`, `Back`, `Recents`, `Power`, `VolumeUp`, `VolumeDown`, `Rotate` |
| `PhoneScreenOrientation` | `Portrait`, `Landscape` |

Fixed GUIDs seeded by `BuiltInPhoneProviders`:

| Provider | Fixed GUID | `ProviderType` | `SupportedOs` | Default State |
| :--- | :--- | :--- | :--- | :--- |
| Simulated (Local Emulator) | `11111111-1111-4111-8111-111111111101` | `Simulated` | `Both` | Enabled (`is_enabled: true`) |
| Local ADB Box (Phase 2) | `11111111-1111-4111-8111-111111111102` | `LocalAdbBox` | `Android` | Disabled (`is_enabled: false`) |
| Local iOS Box (Phase 2) | `11111111-1111-4111-8111-111111111103` | `LocalIosBox` | `iOS` | Disabled (`is_enabled: false`) |
| Cloud Phone API (Phase 2) | `11111111-1111-4111-8111-111111111104` | `CloudApi` | `Both` | Disabled (`is_enabled: false`) |
| Custom HTTP Provider (Phase 2) | `11111111-1111-4111-8111-111111111105` | `CustomHttp` | `Both` | Disabled (`is_enabled: false`) |
| Android Docker (Redroid) | `11111111-1111-4111-8111-111111111106` | `RedroidDocker` | `Android` | Enabled (`is_enabled: true`) |

### 3.3 Endpoint Details

#### `GET /api/v1/phones/providers`

**Response (`200 OK` — array of `PhoneProviderResponse`):**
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

Returns the bootstrap app catalog (11 built-in apps in `PhoneAppCatalogService`; overridable via `AppSettings` key `phones.app_catalog_override`).

**Response (`200 OK` — single item sample):**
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

- Body is optional (defaults: `os_type = "Android"`, `provider_id = SimulatedId`, `ram_mode = "Balanced"`, name auto-generated as UUID v4).

**Sample Request:**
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
  "notes": "Test device"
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
  "notes": "Test device",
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

- Accepts `name`, `provider_id`, `group_id`, `proxy_id`, `network_mode` (`"direct"` | `"proxy"` | `"vpn"`), `vpn_profile_id`, `use_simulated_sim` (defaults to `false` on create), `remote_device_id`, `tag_ids`, `notes`, `device_spec`, `ram_mode`, and `bootstrap_apps`.
- When `network_mode` is `"vpn"`, a valid `vpn_profile_id` from the shared VPN Vault is required (`400 validation_error` if missing).
- Pass `00000000-0000-0000-0000-000000000000` for `group_id`, `proxy_id`, or `vpn_profile_id` to clear the reference.
- **Response:** `200 OK` (`PhoneProfileResponse`).

#### `DELETE /api/v1/phones/{id}?force=true`

- Deletes the database record and `phones/<id>/`. Returns `409 phone_running` when active without `?force=true`.
- **Response:** `204 No Content`.

#### `POST /api/v1/phones/{id}/start`

- Boots the device. After reaching `Running`, `PhoneManagerService` attempts to install any `bootstrap_apps` not yet recorded in `installed_bootstrap_apps` (a single failed app **does not** abort the running phone session).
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
- **`control_endpoint` format:**
  - `RedroidDocker`: `adb://127.0.0.1:<port>` (allocated from `15555–15655` by default).
  - `Simulated`: `sim://127.0.0.1/<phone_id>`.
- **Common errors:** `404`, `409` (`phone_already_running`), `501` (`provider_not_supported`), `502` (`vpn_unreachable` — fail-closed Kill-Switch blocked startup), `503` (`vpn_binary_missing` — `sing-box` engine missing).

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

- Returns `PhoneLifecycleResponse` (`200 OK`). Returns `409 phone_not_running` if the phone is not started.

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

**Response (`200 OK` — array of `InstalledPhoneApp`):**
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

- Requires `package_id` and `display_name`. `version` defaults to `"1.0.0"`.
- For `RedroidDocker`, **`source_path` is required** and must point to an existing `.apk`, `.xapk`, or `.apkm` file on the API host (split APK bundles are automatically installed via `pm install-create` / `install-write` / `install-commit`).

**Sample Request:**
```json
{
  "package_id": "org.fdroid.fdroid",
  "display_name": "F-Droid",
  "version": "latest",
  "source_path": "/home/user/Downloads/F-Droid.apk"
}
```

**Response (`201 Created`):** The installed `InstalledPhoneApp` object (`Location: /api/v1/phones/{id}/apps`).

#### `POST /api/v1/phones/{id}/input`

- Dispatches a single interaction command based on `command_type`:
  - `Tap`: requires `x`, `y`.
  - `Swipe`: requires `x`, `y`, `end_x`, `end_y` (optional `duration_ms`, default `300`, clamped to `50–5000` on Redroid).
  - `Text`: requires non-empty `text` (on Redroid, spaces are escaped to `%s` and shell metacharacters are escaped).
  - `KeyEvent`: requires `key_event` (`Home`, `Back`, `Recents`, `Power`, `VolumeUp`, `VolumeDown`, `Rotate`).

**Sample Payloads:**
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

- Returns raw binary PNG bytes with `Content-Type: image/png` (`200 OK`).
- On `RedroidDocker`, runs `docker exec <container> screencap -p` and validates PNG magic bytes. On `Simulated`, renders PNG directly via `PurePngRenderer`.

---

## 4. Integration Recipes

### 4.1 Python + Playwright (Antidetect Browser via CDP)

Install dependencies: `pip install requests playwright` *(no Playwright browser download is needed since it attaches directly to `ws_endpoint`)*.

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
    # 1. Create a profile (or reuse an existing profile_id)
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

    # 2. Launch the browser via REST API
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
        # 3. Attach Playwright over CDP
        with sync_playwright() as p:
            browser = p.chromium.connect_over_cdp(ws_endpoint)
            context = browser.contexts[0] if browser.contexts else browser.new_context()
            page = context.pages[0] if context.pages else context.new_page()
            page.goto("https://example.com", wait_until="domcontentloaded")
            print("Title:", page.title())
            browser.close()
    finally:
        # 4. Always call /stop to flush cookies/SQLite cleanly and release ports + proxy bridge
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

Install: `npm install playwright-core` *(or `puppeteer-core`)*.

```javascript
import { chromium } from "playwright-core";
// Or with Puppeteer:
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

    // Puppeteer equivalent:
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

Creates and starts a Cloud Phone (`Simulated` or `RedroidDocker`), dispatches input via REST, saves a PNG screenshot, and connects ADB TCP when `control_endpoint` starts with `adb://` (ready for ADB commands or Appium `appium:udid`).

```python
import os
import subprocess
import requests

API_BASE = os.environ.get("MANAGER_PROFILE_API_URL", "http://127.0.0.1:19995")
API_KEY = os.environ.get("MP_API_KEY", "")
HEADERS = {"Content-Type": "application/json"}
if API_KEY:
    HEADERS["X-API-Key"] = API_KEY

# Replace with RedroidDockerId when running on Linux with Docker + binder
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
        # Dispatch input via REST API (works for both Simulated and RedroidDocker)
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

        # Fetch screen capture as image/png
        png_resp = requests.get(f"{API_BASE}/api/v1/phones/{phone_id}/screenshot", headers=HEADERS, timeout=15)
        png_resp.raise_for_status()
        with open("phone_screen.png", "wb") as f:
            f.write(png_resp.content)
        print("Saved phone_screen.png:", len(png_resp.content), "bytes")

        # Attach ADB TCP directly when using RedroidDocker
        if endpoint.startswith("adb://"):
            adb_target = endpoint.removeprefix("adb://")
            subprocess.run(["adb", "connect", adb_target], check=True)
            print("ADB connected to", adb_target)
            # For Appium UiAutomator2:
            # capabilities = {"platformName": "Android", "appium:automationName": "UiAutomator2", "appium:udid": adb_target}
    finally:
        requests.post(f"{API_BASE}/api/v1/phones/{phone_id}/stop", headers=HEADERS, timeout=30)


if __name__ == "__main__":
    main()
```

---

## 5. Using Remote Nodes (`ManagerProfile.Node`)

When targeting a Linux VPS running `ManagerProfile.Node`, include the `X-API-Key` header. CLI flags and environment variables parsed in `src/ManagerProfile.Node/Program.cs`:

| CLI Flag | Environment Variable | Default |
| :--- | :--- | :--- |
| `--host <ip>` | `MP_HOST` | `127.0.0.1` |
| `--port <port>` | `MP_PORT` | `19995` |
| `--api-key <secret>` | `MP_API_KEY` | *(empty)* |
| `--allow-non-loopback` | `MP_ALLOW_NON_LOOPBACK=true` | `false` |
| `--db-path <path>` | `MP_DB_PATH` | `<LocalApplicationData>/ManagerProfile/manager_profile.db` |
| `--profiles-dir <path>` | `MP_PROFILES_DIR` | `<LocalApplicationData>/ManagerProfile/profiles` |
| `--cores-dir <path>` | `MP_CORES_DIR` | *(parsed into `NodeConfig`)* |
| `--headless` / `--no-headless` | `MP_HEADLESS=true\|false` | `true` (`--headless=new`) |
