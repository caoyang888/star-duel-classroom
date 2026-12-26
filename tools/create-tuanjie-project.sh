#!/usr/bin/env bash
set -euo pipefail
repo="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
if [[ $# != 1 || ! -f "$1" || ! -x "$1" ]]; then
  printf '%s\n' '用法：tools/create-tuanjie-project.sh /absolute/path/to/Tuanjie' >&2
  exit 64
fi
editor="$(cd -- "$(dirname -- "$1")" && pwd)/$(basename -- "$1")"
project="$repo/UnityProject"
expected='2022.3.62t20'
mkdir -p "$repo/artifacts"
log="$repo/artifacts/tuanjie-create.log"
version="$("$editor" -version)"
if ! sed 's/\.git\.tuanjie\/.*$//' <<< "$version" | grep -Fqx "$expected"; then
  printf '需要团结 %s，实际输出：%s\n' "$expected" "$version" >&2
  exit 65
fi
if ! "$editor" -batchmode -nographics -quit -projectPath "$project" -logFile "$log"; then
  printf '团结项目导入失败，查看：%s\n' "$log" >&2
  exit 1
fi
if [[ ! -s "$project/ProjectSettings/ProjectVersion.txt" || ! -d "$project/Assets" ]]; then
  printf '找不到生成的项目文件，查看：%s\n' "$log" >&2
  exit 1
fi
cat "$project/ProjectSettings/ProjectVersion.txt"
