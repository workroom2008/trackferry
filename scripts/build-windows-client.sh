#!/usr/bin/env bash
# Builds the Windows installer on a Windows machine over SSH; called by scripts/publish.sh.
# The machine is named in .private/windows-build.env (never in Git):
#   TRACKFERRY_WIN_HOST=<ssh 别名>  TRACKFERRY_WIN_ROOT=<盘符:/目录>
#   TRACKFERRY_WIN_RUST=<盘符:/目录>   可选：rustup 装在别处时，含 .cargo 和 .rustup 的目录
set -euo pipefail
cd "$(dirname "$0")/.."

[ ! -f .private/windows-build.env ] || . .private/windows-build.env
host="${TRACKFERRY_WIN_HOST:?在 .private/windows-build.env 里写上 TRACKFERRY_WIN_HOST（Windows 构建机的 ssh 别名）}"
root="${TRACKFERRY_WIN_ROOT:?在 .private/windows-build.env 里写上 TRACKFERRY_WIN_ROOT（构建机上的工作目录，如 D:/tf-build）}"
[[ "$host" =~ ^[A-Za-z0-9._-]+$ && "$host" != -* ]] || { echo "Windows 构建机名称无效" >&2; exit 1; }
[[ "$root" =~ ^[A-Za-z]:/([A-Za-z0-9._-]+/)*[A-Za-z0-9._-]+$ ]] || { echo "Windows 构建目录无效" >&2; exit 1; }
rust="${TRACKFERRY_WIN_RUST:-}"
[ -z "$rust" ] || [[ "$rust" =~ ^[A-Za-z]:/([A-Za-z0-9._-]+/)*[A-Za-z0-9._-]+$ ]] || { echo "Windows Rust 目录无效" >&2; exit 1; }
version="$(tr -d '[:space:]' < VERSION)"
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || exit 1
local_stage="$(mktemp -d "${TMPDIR:-/tmp}/trackferry-setup.XXXXXX")"
trap 'rm -f "$local_stage/source.tar.gz" "$local_stage/setup.exe"; rmdir "$local_stage"' EXIT
remote_stage="$root/$(basename "$local_stage")"
asset="trackferry-windows-$version-x64-setup.exe"

git ls-files -z --cached --others --exclude-standard -- VERSION internal/names/t2s.txt internal/update/release-public-key.txt \
  native-core/Cargo.lock native-core/Cargo.toml native-core/crates native-core/include native-core/testdata windows-native/src windows-native/installer windows-native/contract |
  perl -0ne 'chomp; print "$_\0" if -e' |  # 工作区里删了还没提交的文件不打包
  COPYFILE_DISABLE=1 tar --no-xattrs --null -czf "$local_stage/source.tar.gz" -T -
ssh -o BatchMode=yes "$host" "powershell -NoProfile -Command \"New-Item -ItemType Directory -Path '$remote_stage' | Out-Null\""
scp -q "$local_stage/source.tar.gz" "$host:$remote_stage/"
ssh -o BatchMode=yes "$host" "tar -xzf $remote_stage/source.tar.gz -C $remote_stage"
if [ -n "$rust" ]; then
  # ssh 登录不读用户配置：把 rustup 的 cargo 放到前面。用 -EncodedCommand，免得 $ 被外层 shell 展开
  ps="\$env:Path='$rust/.cargo/bin;'+\$env:Path; \$env:RUSTUP_HOME='$rust/.rustup'; & '$remote_stage/windows-native/installer/build.ps1' -ToolchainRoot $root; exit \$LASTEXITCODE"
  ssh -o BatchMode=yes "$host" "powershell -NoProfile -ExecutionPolicy Bypass -EncodedCommand $(printf '%s' "$ps" | iconv -t UTF-16LE | base64 | tr -d '\n')"
else
  ssh -o BatchMode=yes "$host" "powershell -NoProfile -ExecutionPolicy Bypass -File $remote_stage/windows-native/installer/build.ps1 -ToolchainRoot $root"
fi
scp -q "$host:$remote_stage/$asset" "$local_stage/setup.exe"
mkdir -p dist
install -m 644 "$local_stage/setup.exe" "dist/$asset"
shasum -a 256 "dist/$asset"
