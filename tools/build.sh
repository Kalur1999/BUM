#!/bin/sh
# Build the module and print compact errors (exit 1 on failure). Usage: tools/build.sh [--install]
cd "$(dirname "$0")/.." || exit 1
dotnet build src/BetterUnturnedMaps/BetterUnturnedMaps.csproj -c Release > /tmp/bum_build.txt 2>&1
python tools/buildlog.py /tmp/bum_build.txt
status=$?
tail -4 /tmp/bum_build.txt | grep -E "Error|Elapsed"
[ $status -ne 0 ] && exit 1
if [ "$1" = "--install" ]; then
  powershell -ExecutionPolicy Bypass -File tools/install.ps1
fi
exit 0
