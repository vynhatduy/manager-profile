# Changelog

All notable changes to **ManagerProfile** will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added
- **`chore/repo-setup` (2026-12-22):**
  - Thiết lập `.gitignore` chuẩn cho .NET 8 / C# / Avalonia / SQLite / IDE / OS / dữ liệu runtime (`cores/`, `profiles/`, `user-data-dir/`, `.runtime-data/`, `*.db*`, logs, secrets).
  - Thiết lập `.dockerignore` tối ưu Docker build context.
  - Thiết lập môi trường phát triển `.NET 8 SDK` hoàn toàn trong Docker (`docker/Dockerfile.dotnet`, `docker-compose.yml` với named volume `nuget-cache`, non-root UID/GID `1000:1000` và GUI profile tùy chọn qua X11).
  - Tạo `AGENTS.md` quy định luật làm việc bắt buộc, nổi bật là **Zero-Repeat Bugs Rule** (mọi lỗi xảy ra phải viết code xử lý tận gốc + regression test pass để không tái diễn + ghi vào `CHANGELOG.md`), quy tắc Docker-only `.NET`, Git branching/push và approval gate tuần tự.
  - Đưa đặc tả dự án `docs/project_spec_master_prompt.md` vào quản lý phiên bản Git.
