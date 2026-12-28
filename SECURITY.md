# Security Policy

## Supported versions

Only the **latest release** of ManagerProfile receives security fixes. Please update to the newest version before reporting an issue — the app updates itself from v1.1.1, or download it from the [releases page](https://github.com/vynhatduy/manager-profile/releases/latest).

| Version | Supported |
|---|---|
| Latest release | ✅ |
| Older releases | ❌ |

## Reporting a vulnerability

**Do not open a public issue for security vulnerabilities.**

Report privately through GitHub Security Advisories:
https://github.com/vynhatduy/manager-profile/security/advisories/new

Please include:

- Affected version and operating system
- Steps to reproduce, or a proof of concept
- Impact: what an attacker could read, change, or execute
- Any suggested fix, if you have one

You can expect an acknowledgement within a few days. Once a fix is released, the advisory will be published with credit to the reporter (unless you prefer to stay anonymous).

## Scope notes

ManagerProfile is a local-first desktop app: profiles, fingerprints and credentials stay on the user's device, and the REST API binds to `127.0.0.1` by default. Reports about the local API should note whether an API key was configured. Issues that require an already-compromised machine or physical access are generally out of scope, but send them anyway if the impact is surprising.

> 🇻🇳 Tiếng Việt: chỉ bản phát hành mới nhất được vá bảo mật. Đừng mở issue công khai cho lỗ hổng — hãy báo riêng tư qua GitHub Security Advisories theo link trên, kèm phiên bản, hệ điều hành, các bước tái hiện và mức ảnh hưởng.
