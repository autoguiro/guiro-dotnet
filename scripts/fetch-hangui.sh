#!/usr/bin/env bash
# Puts the hangui release named by HANGUI_VERSION where the build and the tests look for it
# (contracts.md §11.5): never hangui's sources, only its release artifacts.
#
#   scripts/fetch-hangui.sh              # from the GitHub release v$(cat HANGUI_VERSION)
#   scripts/fetch-hangui.sh DIST_DIR     # from a local build: dist/ of hangui's scripts/conformance-release.sh
#
# Leaves:
#   .hangui/hangui[.exe]                          HANGUI_BIN of the tests
#   .hangui/hangui-conformance-<version>/         the conformance suite (cases.json, fixtures/)
#   checksums.json                                sha256 table compiled into the package (release only)
# Base address: HANGUI_DOWNLOAD_URL, as for the SDK itself (default: the GitHub releases of insigmo/hangui).
# Linux, macOS, Windows (Git Bash); needs curl, gzip, tar.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"
version="$(tr -d '[:space:]' < HANGUI_VERSION)"

case "$(uname -s)" in
  Linux*) os=linux; exe="" ;;
  Darwin*) os=macos; exe="" ;;
  MINGW*|MSYS*|CYGWIN*) os=windows; exe=".exe" ;;
  *) echo "fetch-hangui: unknown OS $(uname -s)" >&2; exit 1 ;;
esac
case "$(uname -m)" in
  x86_64|amd64) arch=x86_64 ;;
  aarch64|arm64) arch=arm64 ;;
  *) echo "fetch-hangui: unknown architecture $(uname -m)" >&2; exit 1 ;;
esac

rm -rf .hangui
mkdir -p .hangui
suite="hangui-conformance-$version.tar.gz"

if [ $# -ge 1 ]; then
  dist="$1"
  cp "$dist/hangui-$version-$os-$arch$exe" ".hangui/hangui$exe"
  gzip -dc "$dist/$suite" | tar -C .hangui -xf -   # a pipe: tar reads "C:/…" as a remote host
  echo "fetch-hangui: local build $version from $dist (no checksums.json: the package cannot download hangui)"
else
  base="${HANGUI_DOWNLOAD_URL:-https://github.com/insigmo/hangui/releases/download}"
  base="${base%/}/v$version"
  echo "fetch-hangui: $base"
  curl -fsSL --retry 3 -o checksums.json "$base/checksums.json"
  curl -fsSL --retry 3 -o ".hangui/hangui.gz" "$base/hangui-$version-$os-$arch.gz"
  curl -fsSL --retry 3 -o ".hangui/$suite" "$base/$suite"
  gzip -dc ".hangui/hangui.gz" > ".hangui/hangui$exe"
  rm ".hangui/hangui.gz"
  gzip -dc ".hangui/$suite" | tar -C .hangui -xf -
  rm ".hangui/$suite"

  expected="$(grep -oE "\"[^\"]*$os-$arch[^\"]*\"[[:space:]]*:[[:space:]]*\"[0-9a-fA-F]{64}\"" checksums.json \
              | grep -oE '[0-9a-fA-F]{64}' | head -1 | tr 'A-F' 'a-f')"
  if command -v sha256sum >/dev/null 2>&1; then
    actual="$(sha256sum ".hangui/hangui$exe" | cut -d' ' -f1)"
  else
    actual="$(shasum -a 256 ".hangui/hangui$exe" | cut -d' ' -f1)"
  fi
  if [ -z "$expected" ] || [ "$expected" != "$actual" ]; then
    echo "fetch-hangui: sha256 of hangui-$version-$os-$arch is $actual, checksums.json says '${expected}'" >&2
    exit 1
  fi
fi

chmod +x ".hangui/hangui$exe"
".hangui/hangui$exe" version --format json
echo "fetch-hangui: HANGUI_BIN=$root/.hangui/hangui$exe"
