#!/usr/bin/env bash
# Builds DocuMind on Linux: tests, self-contained win-x64 publish, portable ZIP and DocuMind-Setup.exe.
# Needs: .NET 10 SDK, python3, zip, NSIS 3. Usage: build/build.sh [--skip-tests]
set -euo pipefail
cd "$(dirname "$0")/.."
VERSION=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
OUT=$PWD/artifacts; APP=$OUT/DocuMind
rm -rf "$OUT"; mkdir -p "$APP"
[ "${1:-}" = "--skip-tests" ] || dotnet test tests/DocuMind.Tests -c Release
dotnet publish src/DocuMind.App -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o "$APP"
python3 build/make-file-list.py "$APP" "$OUT/install-files.nsh"
(cd installer && makensis -V2 -INPUTCHARSET UTF8 -DVERSION="$VERSION" -DSOURCE="$APP" -DFILELIST="$OUT/install-files.nsh" -DOUTPUT="$OUT/DocuMind-Setup.exe" DocuMind.nsi)
(cd "$OUT" && zip -qr9 "DocuMind-$VERSION-portable-win-x64.zip" DocuMind)
rm "$OUT/install-files.nsh"
(cd "$OUT" && sha256sum DocuMind-Setup.exe ./*.zip | sed 's: \./: :' > SHA256SUMS.txt)
ls -la "$OUT"
