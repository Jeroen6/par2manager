#!/usr/bin/env bash
# Builds a small root with every layout and problem the indexer must handle.
# Needs par2 (par2cmdline or par2cmdline-turbo) on PATH. Total size well under 1 MB.
set -euo pipefail
out="${1:?usage: make-fixtures.sh <empty-dir>}"
mkdir -p "$out"; cd "$out"
P() { par2 create -q -q -s4096 -r10 -n1 "$@" >/dev/null; }
blob() { mkdir -p "$(dirname "$1")"; head -c "$2" /dev/urandom > "$1"; }

# 1. per file
blob video/movie.bin 200000
(cd video && P movie.bin.par2 movie.bin)

# 2. per folder, plus an overlapping per-file set on a.jpg
for f in a b c d e; do blob "photos/$f.jpg" 20000; done
(cd photos && P photos.par2 a.jpg b.jpg c.jpg d.jpg e.jpg && P a.jpg.par2 a.jpg)

# 3. multi-folder: names carry subfolder paths
blob music/A/x.mp3 30000; blob music/B/y.mp3 30000; blob music/B/z.mp3 30000
(cd music && P music.par2 A/x.mp3 B/y.mp3 B/z.mp3)

# 4. par2 file stored below the folder its names are relative to (par2cmdline -B)
blob docs/a.txt 5000; blob docs/b.txt 5000; mkdir -p docs/parity
(cd docs && par2 create -q -q -s4096 -r10 -n1 -B "$PWD" parity/docs.par2 a.txt b.txt >/dev/null)

# 5. non-ASCII names
blob "ünïcode/café.txt" 4000; blob "ünïcode/日本.txt" 4000
(cd "ünïcode" && P set.par2 "café.txt" "日本.txt")

# 6. missing member
blob gone/keep.dat 8000; blob gone/lost.dat 8000
(cd gone && P gone.par2 keep.dat lost.dat && rm lost.dat)

# 7. changed: size differs / same size but newer mtime
blob changed/grown.dat 8000; blob changed/touched.dat 8000
(cd changed && P grown.dat.par2 grown.dat && P touched.dat.par2 touched.dat \
  && touch -d '2020-01-01' *.par2 && head -c 10 /dev/urandom >> grown.dat \
  && head -c 8000 /dev/urandom > touched.dat)

# 8. orphan: data deleted entirely
blob orphan/old.bin 6000
(cd orphan && P old.bin.par2 old.bin && rm old.bin)

# 9. not covered, and an excluded file
blob loose/new.bin 3000
blob loose/Thumbs.db 100

# 10. damaged par2: corrupt the first packet of the index file; the volume holds copies
blob damaged/data.bin 40000
(cd damaged && P data.bin.par2 data.bin)
printf 'XXXXXXXXXXXXXXXX' | dd of=damaged/data.bin.par2 bs=1 seek=100 conv=notrunc status=none

# 11. a .par2manager folder that must never be walked
mkdir -p .par2manager && echo '{}' > .par2manager/root.json

echo "fixtures in $out: $(du -sh . | cut -f1)"
