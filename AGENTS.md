# Project Rules & Engineering Standards (`ManagerProfile`)

Các quy tắc này là **bắt buộc** trong toàn bộ vòng đời phát triển dự án `ManagerProfile`.

## 1. Zero-Repeat Bugs (Chống lặp lỗi tuyệt đối)
Khi bất kỳ lỗi nào xảy ra (lỗi biên dịch, warning quan trọng, runtime exception, test fail, edge case, lỗi SQLite/FK/constraint, lỗi đa nền tảng hoặc lỗi cấu hình Docker/CI):
1. **Tìm nguyên nhân gốc rễ:** Tuyệt đối không nuốt exception, không tắt/xóa test, không hardcode workaround tạm thời.
2. **Viết code sửa tận gốc:** Sửa logic hoặc thêm validation/guard phòng vệ để lỗi đó không thể tái diễn ở cả code hiện tại lẫn đường chạy tương tự.
3. **Viết Automated Regression Test:** Mọi lỗi đã xảy ra bắt buộc phải có ít nhất 1 unit test hoặc integration test tái hiện đúng điều kiện gây lỗi và **pass 100%** sau khi sửa.
4. **Ghi nhận vào Changelog:** Thêm mục dưới `### Fixed` trong `docs/CHANGELOG.md` gồm: mô tả lỗi, nguyên nhân gốc rễ, cách xử lý và tên test hồi quy (regression test) bảo vệ lỗi đó.

## 2. Môi trường .NET 8 chạy trong Docker
- **Không cài `.NET SDK` trực tiếp lên máy host.**
- Mọi lệnh `dotnet` (`new`, `restore`, `build`, `test`, `run`, `publish`) bắt buộc chạy thông qua Docker:
  ```bash
  docker compose run --rm dotnet dotnet <args>
  ```
- Container phải chạy bằng non-root UID/GID (`1000:1000` mặc định) để tránh file sinh ra trong workspace bị sở hữu bởi `root`.
- Dùng named volume `nuget-cache` để lưu cache NuGet bền vững giữa các lần chạy.

## 3. Git Branching & GitHub Push
- **Không commit tính năng trực tiếp vào `main`.**
- Mỗi task / thay đổi bắt buộc checkout nhánh riêng đúng quy ước (`chore/...`, `feat/...`, `fix/...`) theo lộ trình trong `docs/project_spec_master_prompt.md`.
- Chỉ push nhánh lên GitHub (`git push -u origin <branch>`) khi:
  - Build (`Release`) thành công trong Docker.
  - Toàn bộ Unit & Integration Test pass 100%.
  - `docs/CHANGELOG.md` đã được cập nhật.
  - `git status` sạch, không dính file bị cấm bởi `.gitignore`.
- Giữ nhánh đã push để người dùng review/duyệt trước khi merge vào `main`.

## 4. Changelog bắt buộc
- Duy trì `docs/CHANGELOG.md` theo chuẩn [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) và Semantic Versioning.
- Cập nhật sau mỗi branch/task và mọi bản sửa lỗi (`Added`, `Changed`, `Fixed`, `Security`, `Removed`).

## 5. Thực thi tuần tự & Điểm dừng duyệt (Approval Gate)
- Thực thi lần lượt từng task theo spec, không nhảy cóc và không gộp nhiều task vào một commit/branch.
- Hoàn thành xong mỗi task phải dừng lại, báo cáo cấu trúc đã tạo, kết quả `dotnet build` / `dotnet test`, link/tên nhánh đã push và chờ người dùng duyệt trước khi sang task tiếp theo.

## 6. TDD, Chất lượng & Kiến trúc
- Viết Unit Test / Integration Test cho mọi logic lõi (Repository, Fingerprint consistency, Proxy Bridge, CLI Args mapping, Local API, Process Manager).
- Chỉ đánh dấu hoàn thành task khi `dotnet build` và `dotnet test` đạt 100% pass.
- **0% Web / WebView** cho UI ứng dụng quản lý (Avalonia UI v11+ native render GPU bằng Skia, mục tiêu `< 80 MB RAM`).
- **Tối giản dependency:** ưu tiên thư viện chuẩn .NET 8 BCL; tránh thêm thư viện ngoài không cần thiết.

## 7. An toàn tiến trình & Độc lập nền tảng
- Mọi lời gọi OS API (Win32, macOS, Linux) phải bọc qua interface trong `ManagerProfile.Platform`.
- Sử dụng `OperatingSystem.IsWindows()`, `OperatingSystem.IsMacOS()`, `OperatingSystem.IsLinux()` để luôn biên dịch sạch trên cả 3 hệ điều hành.
- Đóng/crash app hoặc dừng profile phải giải phóng sạch tiến trình con và cổng mạng cục bộ.

## 8. Vệ sinh Repository
- Tuân thủ nghiêm ngặt `.gitignore` và `.dockerignore`.
- Tuyệt đối không commit `bin/`, `obj/`, `publish/`, `.vs/`, `.idea/`, `TestResults/`, file SQLite runtime (`*.db*`, `*.sqlite*`), `cores/`, `profiles/`, `user-data-dir/`, `.runtime-data/`, logs, hay secrets/tokens/certificates.
