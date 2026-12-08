#!/usr/bin/env bash
# 把 PCL UL 主程序包进引导器，生成单个 exe（仍是 framework-dependent，不塞运行时）
# 用法: ./build_bootstrapper.sh <主程序exe> <x64|arm64> <输出exe>
set -euo pipefail
cd "$(dirname "$0")"

APP="${1:?用法: build_bootstrapper.sh <主程序exe> <x64|arm64> <输出exe>}"
ARCH="${2:?架构: x64 或 arm64}"
OUT="${3:?输出路径}"
APP="$(realpath -m "$APP")"
OUT="$(realpath -m "$OUT")"
ZIG="${ZIG:-/home/user/toolchain/boot/zig-linux-x86_64-0.13.0/zig}"

case "$ARCH" in
  x64)   TARGET="x86_64-windows-gnu" ;;
  arm64) TARGET="aarch64-windows-gnu" ;;
  *) echo "不支持的架构: $ARCH" >&2; exit 1 ;;
esac

TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

echo "[1/2] 编译引导器 stub ($ARCH) ..."
"$ZIG" cc -target "$TARGET" -O2 -s -Wl,--subsystem,windows -Wl,--entry=WinMainCRTStartup \
  -o "$TMP/stub.exe" bootstrap.c \
  -lwinhttp -lshell32 -luser32 -lgdi32 -lole32 -ladvapi32

echo "[2/2] 追加主程序并写入尾部索引 ..."
python3 - "$TMP/stub.exe" "$APP" "$OUT" <<'PY'
import struct, sys
stub, app, out = sys.argv[1], sys.argv[2], sys.argv[3]
data = open(app, 'rb').read()
h = 2166136261
for b in data:
    h = ((h ^ b) * 16777619) & 0xFFFFFFFF
stub_bytes = open(stub, 'rb').read()
footer = struct.pack('<8sQQII', b'PCLULPKG', len(stub_bytes), len(data), h, 0)
with open(out, 'wb') as f:
    f.write(stub_bytes)
    f.write(data)
    f.write(footer)
print(f"输出 {out}：{len(stub_bytes)+len(data)+len(footer)} 字节（stub {len(stub_bytes)} + 主程序 {len(data)}）")
PY

