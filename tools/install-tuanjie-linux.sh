#!/usr/bin/env bash
set -euo pipefail
version='2022.3.62t20'
expected_bytes='3735530632'
url='https://download.tuanjie.cn/download_tuanjie/cb1d03ff0a43/LinuxEditorInstaller/Tuanjie.tar.xz'
if [[ $# != 1 || "$1" != /* || "$(uname -s)-$(uname -m)" != Linux-x86_64 ]]; then
  printf '%s\n' '用法（Linux x86_64）：tools/install-tuanjie-linux.sh /absolute/persistent/cache' >&2
  exit 64
fi
for cmd in curl stat xz tar find df mktemp flock; do command -v "$cmd" >/dev/null; done
cache="$1"
mkdir -p -- "$cache"
exec 9>"$cache/.tuanjie-$version.lock"
flock 9
dest="$cache/tuanjie-$version"
archive="$dest.tar.xz"
part="$archive.part"
if [[ -d "$dest" ]]; then
  editor="$(find "$dest" -maxdepth 4 -type f -name Tuanjie -perm /111 -print -quit)"
  if [[ -n "$editor" ]]; then printf '%s\n' "$editor"; exit 0; fi
  printf '目标目录不完整，请检查：%s\n' "$dest" >&2
  exit 73
fi
available_kib="$(df -Pk -- "$cache" | awk 'END{print $4}')"
if (( available_kib < 12 * 1024 * 1024 )); then
  printf '%s\n' '可用磁盘不足 12 GiB；请使用容量足够的持久缓存盘。' >&2
  exit 73
fi
if [[ ! -f "$archive" ]]; then
  if [[ ! -f "$part" || "$(stat -c %s -- "$part")" != "$expected_bytes" ]]; then
    curl --fail --location --retry 3 --connect-timeout 20 --continue-at - --output "$part" "$url" >&2
  fi
  [[ "$(stat -c %s -- "$part")" == "$expected_bytes" ]]
  xz --test -- "$part"
  mv -- "$part" "$archive"
else
  [[ "$(stat -c %s -- "$archive")" == "$expected_bytes" ]]
  xz --test -- "$archive"
fi
tmp="$(mktemp -d -- "$cache/.tuanjie-extract.XXXXXXXX")"
trap 'rm -rf -- "$tmp"' EXIT
tar --no-same-owner -xJf "$archive" -C "$tmp"
editor="$(find "$tmp" -maxdepth 4 -type f -name Tuanjie -perm /111 -print -quit)"
[[ -n "$editor" ]]
relative="${editor#"$tmp"/}"
mv -- "$tmp" "$dest"
trap - EXIT
printf '%s\n' "$dest/$relative"
