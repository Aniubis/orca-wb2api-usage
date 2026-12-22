#!/usr/bin/env bash
# Install (or update) the WB2API Usage Orca plugin on macOS from this folder.
# Usage: bash scripts/install-macos.sh   (optional: ORCA_BIN=/path/to/orca)
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
ORCA_BIN="${ORCA_BIN:-orca}"

if ! command -v "$ORCA_BIN" >/dev/null 2>&1; then
  echo "找不到 orca CLI。请先在 Orca 里安装命令行工具，或指定 ORCA_BIN=/path/to/orca。" >&2
  exit 1
fi

if [ "$(uname -s)" != "Darwin" ]; then
  echo "提示：本脚本面向 macOS；当前系统为 $(uname -s)，仍会尝试安装。" >&2
fi

cd "$ROOT"

echo "== 1/3 校验插件清单 / validate"
"$ORCA_BIN" plugin validate "$ROOT" --json

echo "== 2/3 运行单元测试 / test"
if ! "$ORCA_BIN" plugin test "$ROOT" --json; then
  echo "单元测试未通过（若在受限终端里出现 spawn EPERM，请在普通终端重试）。" >&2
  exit 1
fi

echo "== 3/3 安装到 Orca / install"
OUT="$("$ORCA_BIN" plugin install "$ROOT" --json 2>&1 || true)"
printf '%s\n' "$OUT"

FP="$(printf '%s\n' "$OUT" | sed -n 's/.*"fingerprint"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' | head -n 1)"
if [ -n "$FP" ]; then
  echo "== 使用审批指纹完成授权安装 / approve"
  "$ORCA_BIN" plugin install "$ROOT" --approve "$FP" --json
else
  echo "插件已安装，或无需审批。如上方提示需要 --approve，请按其中给出的命令执行。"
fi

echo "完成。安装后 Orca 状态栏左侧会显示「WB2API 未配置」，点击它填入额度接口地址与只读 Token 即可。"
