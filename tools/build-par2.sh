#!/usr/bin/env bash
# Builds par2cmdline-turbo from external/par2cmdline-turbo with autotools.
#
# Output: tools/par2/linux-<arch>/par2 plus COPYING. The build runs on a copy of the source under
# tools/par2/obj, so the subtree folder never gets build output in it. The build is skipped when the
# existing binary was built from the same source (git tree ID of the subtree folder).
#
# Debian/Ubuntu: sudo apt install build-essential autoconf automake
# Usage: tools/build-par2.sh [--force]
set -euo pipefail

repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
src="$repo/external/par2cmdline-turbo"
case "$(uname -m)" in
  x86_64|amd64) arch=x64 ;;
  aarch64|arm64) arch=arm64 ;;
  *) arch="$(uname -m)" ;;
esac
case "$(uname -s)" in
  Linux) rid="linux-$arch" ;;
  Darwin) rid="osx-$arch" ;;
  *) rid="$(uname -s | tr '[:upper:]' '[:lower:]')-$arch" ;;
esac
out="$repo/tools/par2/$rid"
obj="$repo/tools/par2/obj/$rid"
force=0
[[ "${1:-}" == "--force" ]] && force=1

[[ -f "$src/configure.ac" ]] || { echo "Source not found in $src" >&2; exit 1; }
for tool in autoreconf automake make g++; do
  command -v "$tool" >/dev/null || { echo "$tool not found: install build-essential autoconf automake" >&2; exit 1; }
done

# Identify the source by the git tree ID of the folder: it changes with upstream updates and local patches.
source_id="$(git -C "$repo" rev-parse HEAD:external/par2cmdline-turbo 2>/dev/null || true)"
dirty="$(git -C "$repo" status --porcelain -- external/par2cmdline-turbo 2>/dev/null || true)"
[[ -n "$dirty" ]] && source_id="$source_id+dirty"

# dotnet build runs this script once for every project that imports par2.targets, in parallel. Both
# would build in the same obj folder, so one builds and the others wait here, then find the binary up
# to date. flock is in util-linux; without it (macOS) builds are not serialized.
mkdir -p "$repo/tools/par2"
if command -v flock >/dev/null; then
  exec 9>"$repo/tools/par2/.build.lock"
  flock 9
fi
if [[ $force -eq 0 && -z "$dirty" && -n "$source_id" && -x "$out/par2" && -f "$out/.source" \
      && "$(cat "$out/.source")" == "$source_id" ]]; then
  echo "par2 is up to date: $out/par2"
  exit 0
fi

echo "Copying source to $obj"
rm -rf "$obj"
mkdir -p "$obj"
tar -C "$src" --exclude=./tests --exclude=./.github -cf - . | tar -C "$obj" -xf -

cd "$obj"
# Upstream's Makefile.am lists the test scripts; give automake empty stand-ins so it does not fail.
if grep -q '^TESTS' Makefile.am 2>/dev/null; then
  mkdir -p tests
  (cd "$src" && find tests -type f) | while read -r f; do mkdir -p "$(dirname "$f")"; : > "$f"; done
fi

echo "Configuring"
# Through sh: a source archive unpacked without execute bits (a GitHub zip, say) cannot run them directly.
sh ./automake.sh >/dev/null
sh ./configure --quiet
echo "Building with $(nproc) jobs"
make -s -j"$(nproc)" par2

mkdir -p "$out"
cp par2 "$out/par2"
cp "$src/COPYING" "$out/COPYING"
printf '%s' "$source_id" > "$out/.source"
echo "Built $out/par2 ($("$out/par2" -V 2>&1 | head -1))"
