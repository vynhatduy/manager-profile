#!/usr/bin/env bash
# Tiện ích dựng image Redroid (Android 11/12) có tích hợp libndk_translation (chạy app ARM như Facebook/TikTok/Shopee/Zalo)
# trên máy host Linux x86_64 (Linux Mint / Ubuntu).
#
# Cách sử dụng:
#   chmod +x scripts/build-redroid-arm.sh
#   ./scripts/build-redroid-arm.sh 12.0.0
#
# Sau khi build xong, mở ManagerProfile -> Cloud Phone -> Nhà cung cấp (Providers)
# và đổi ImageName sang: redroid/redroid:12.0.0-ndk-latest (hoặc phiên bản bạn đã build).

set -euo pipefail

ANDROID_VERSION="${1:-12.0.0}"
WORK_DIR="${HOME}/.cache/manager-profile/redroid-script"
TAG_NAME="redroid/redroid:${ANDROID_VERSION}-ndk-latest"

echo "=== Dựng image Redroid ${ANDROID_VERSION} kèm libndk_translation (ARM64) ==="

if ! command -v docker >/dev/null 2>&1; then
  echo "Lỗi: Chưa cài Docker. Hãy cài docker.io trước."
  exit 1
fi

if ! command -v python3 >/dev/null 2>&1 || ! command -v git >/dev/null 2>&1; then
  echo "Đang cần python3 và git (chạy: sudo apt install -y git python3 python3-pip)"
  exit 1
fi

mkdir -p "$(dirname "${WORK_DIR}")"
if [ ! -d "${WORK_DIR}" ]; then
  git clone --depth 1 https://github.com/ayasa520/redroid-script.git "${WORK_DIR}"
fi

cd "${WORK_DIR}"
python3 -m pip install -q --user -r requirements.txt || true
python3 redroid.py -a "${ANDROID_VERSION}" -n

echo ""
echo "Hoàn tất! Hãy kiểm tra image mới bằng lệnh: docker images | grep redroid"
echo "Sau đó cấu hình ImageName trong ManagerProfile -> Cloud Phone -> Nhà cung cấp (Providers)."
echo "Gợi ý tag thường gặp: ${TAG_NAME}"
