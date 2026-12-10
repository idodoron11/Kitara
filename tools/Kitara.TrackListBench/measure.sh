#!/usr/bin/env bash
# The track list's in-app sanity measurement (Windows, Git Bash): Native AOT builds of the bench
# and the Library generator, 100k- and 500k-Track Libraries, then three bench runs per size.
# Results are appended to <out dir>/results.txt.
#
#   tools/Kitara.TrackListBench/measure.sh <out dir> [affinity mask in hex, e.g. 55]
#
# Building takes a few minutes and may run with the PC in use. The runs (about 25 s each, six in
# all) start after "Runs start now": leave the PC alone and keep the screen awake until "Done".
set -euo pipefail

out=$(realpath -m "${1:?usage: measure.sh <out dir> [affinity hex]}")
affinity=${2:-}
repo=$(cd "$(dirname "$0")/../.." && pwd)
mkdir -p "$out"
export PATH="$PATH:/c/Program Files (x86)/Microsoft Visual Studio/Installer" # vswhere, for the AOT linker

echo "Building (Native AOT)..."
dotnet publish "$repo/tools/Kitara.TrackListBench" -c Release -r win-x64 -o "$out/bench" -v quiet -nologo
dotnet build "$repo/tools/Kitara.LibraryGen" -c Release -v quiet -nologo

for size in 100k 500k; do
  if [ ! -f "$out/libraries/$size/library.db" ]; then
    dotnet "$repo/tools/Kitara.LibraryGen/bin/Release/net10.0/Kitara.LibraryGen.dll" "$out/libraries/$size" "$size" | tr '\r' '\n' | tail -1
  fi
done

echo "Runs start now: leave the PC alone and keep the screen awake."
sleep 5
for size in 100k 500k; do
  for run in 1 2 3; do
    echo "  $size run $run"
    bench=$(cygpath -w "$out/bench/Kitara.TrackListBench.exe")
    library=$(cygpath -w "$out/libraries/$size")
    results=$(cygpath -w "$out/results.txt")
    # Run the bench directly: `cmd //c start "title"` loses the title's quotes under Git Bash,
    # so Windows takes the title for the program.
    if [ -n "$affinity" ]; then
      powershell -NoProfile -Command "\$p = Start-Process -FilePath '$bench' -ArgumentList '\"$library\"','\"$results\"' -PassThru; \$p.ProcessorAffinity = 0x$affinity; \$p.WaitForExit()"
    else
      "$bench" "$library" "$results"
    fi
    sleep 3
  done
done
echo "Done. Results: $out/results.txt"
