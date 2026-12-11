#!/usr/bin/env bash
# Puts the guiro release named by GUIRO_VERSION where the build and the tests look for it
# (contracts.md §11.5): never guiro's sources, only its release artifacts.
#
#   scripts/fetch-guiro.sh              # from the GitHub release v$(cat GUIRO_VERSION)
#   scripts/fetch-guiro.sh DIST_DIR     # from a local build: dist/ of guiro's scripts/conformance-release.sh
#
# Leaves:
#   .guiro/guiro[.exe]                          GUIRO_BIN of the tests
#   .guiro/guiro-conformance-<version>/         the conformance suite (cases.json, fixtures/)
#   checksums.json                                sha256 table compiled into the package (release only)
# Base address: GUIRO_DOWNLOAD_URL, as for the SDK itself (default: the GitHub releases of autoguiro/guiro).
# Linux, macOS, Windows (Git Bash); needs curl, gzip, tar.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"
version="$(tr -d '[:space:]' < GUIRO_VERSION)"

case "$(uname -s)" in
  Linux*) os=linux; exe="" ;;
  Darwin*) os=macos; exe="" ;;
  MINGW*|MSYS*|CYGWIN*) os=windows; exe=".exe" ;;
  *) echo "fetch-guiro: unknown OS $(uname -s)" >&2; exit 1 ;;
esac
case "$(uname -m)" in
  x86_64|amd64) arch=x86_64 ;;
  aarch64|arm64) arch=arm64 ;;
  *) echo "fetch-guiro: unknown architecture $(uname -m)" >&2; exit 1 ;;
esac

rm -rf .guiro
mkdir -p .guiro
suite="guiro-conformance-$version.tar.gz"

if [ $# -ge 1 ]; then
  dist="$1"
  cp "$dist/guiro-$version-$os-$arch$exe" ".guiro/guiro$exe"
  gzip -dc "$dist/$suite" | tar -C .guiro -xf -   # a pipe: tar reads "C:/…" as a remote host
  echo "fetch-guiro: local build $version from $dist (no checksums.json: the package cannot download guiro)"
else
  base="${GUIRO_DOWNLOAD_URL:-https://github.com/autoguiro/guiro/releases/download}"
  base="${base%/}/v$version"
  echo "fetch-guiro: $base"
  curl -fsSL --retry 3 -o checksums.json "$base/checksums.json"
  curl -fsSL --retry 3 -o ".guiro/guiro.gz" "$base/guiro-$version-$os-$arch.gz"
  curl -fsSL --retry 3 -o ".guiro/$suite" "$base/$suite"
  gzip -dc ".guiro/guiro.gz" > ".guiro/guiro$exe"
  rm ".guiro/guiro.gz"
  gzip -dc ".guiro/$suite" | tar -C .guiro -xf -
  rm ".guiro/$suite"

  expected="$(grep -oE "\"[^\"]*$os-$arch[^\"]*\"[[:space:]]*:[[:space:]]*\"[0-9a-fA-F]{64}\"" checksums.json \
              | grep -oE '[0-9a-fA-F]{64}' | head -1 | tr 'A-F' 'a-f')"
  if command -v sha256sum >/dev/null 2>&1; then
    actual="$(sha256sum ".guiro/guiro$exe" | cut -d' ' -f1)"
  else
    actual="$(shasum -a 256 ".guiro/guiro$exe" | cut -d' ' -f1)"
  fi
  if [ -z "$expected" ] || [ "$expected" != "$actual" ]; then
    echo "fetch-guiro: sha256 of guiro-$version-$os-$arch is $actual, checksums.json says '${expected}'" >&2
    exit 1
  fi
fi

chmod +x ".guiro/guiro$exe"
".guiro/guiro$exe" version --format json
echo "fetch-guiro: GUIRO_BIN=$root/.guiro/guiro$exe"
