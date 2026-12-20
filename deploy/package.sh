#!/usr/bin/env bash
# Builds the add-in for Revit 2026 and 2027 and creates artifacts/DetailConverter-<version>.zip
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
out="$root/artifacts/package"
rm -rf "$out" && mkdir -p "$out"
dotnet build "$root/src/DetailConverter.Revit/DetailConverter.Revit.csproj" -c Release
# OCR language data (Tesseract "fast" models: English, German, Italian), downloaded once.
mkdir -p "$root/deploy/tessdata"
for l in eng deu ita; do
  f="$root/deploy/tessdata/$l.traineddata"
  [ -s "$f" ] || curl -sSL -o "$f" "https://raw.githubusercontent.com/tesseract-ocr/tessdata_fast/main/$l.traineddata"
done
version=$(grep -oP '(?<=<Version>)[^<]+' "$root/Directory.Build.props")
for pair in "2026:net8.0-windows" "2027:net10.0-windows"; do
  rv="${pair%%:*}"; tfm="${pair##*:}"
  bin="$root/src/DetailConverter.Revit/bin/Release/$tfm"
  mkdir -p "$out/$rv/DetailConverter"
  cp "$bin"/*.dll "$out/$rv/DetailConverter/"
  mkdir -p "$out/$rv/DetailConverter/x64" "$out/$rv/DetailConverter/tessdata"
  cp "$bin"/x64/*.dll "$out/$rv/DetailConverter/x64/"
  cp "$root/deploy/tessdata/"*.traineddata "$out/$rv/DetailConverter/tessdata/"
  # Revit provides its own API assemblies.
  rm -f "$out/$rv/DetailConverter/RevitAPI.dll" "$out/$rv/DetailConverter/RevitAPIUI.dll"
  cp "$root/deploy/DetailConverter.addin" "$out/$rv/"
done
cp "$root/deploy/install.ps1" "$root/deploy/README-install.txt" "$out/"
(cd "$out" && zip -qr "$root/artifacts/DetailConverter-$version.zip" .)
echo "Created artifacts/DetailConverter-$version.zip"
