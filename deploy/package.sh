#!/usr/bin/env bash
# Builds the add-in for Revit 2026 and 2027 and creates artifacts/DetailConverter-<version>.zip
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
out="$root/artifacts/package"
rm -rf "$out" && mkdir -p "$out"
dotnet build "$root/src/DetailConverter.Revit/DetailConverter.Revit.csproj" -c Release
version=$(grep -oP '(?<=<Version>)[^<]+' "$root/Directory.Build.props")
for pair in "2026:net8.0-windows" "2027:net10.0-windows"; do
  rv="${pair%%:*}"; tfm="${pair##*:}"
  bin="$root/src/DetailConverter.Revit/bin/Release/$tfm"
  mkdir -p "$out/$rv/DetailConverter"
  cp "$bin"/*.dll "$out/$rv/DetailConverter/"
  # Revit provides its own API assemblies.
  rm -f "$out/$rv/DetailConverter/RevitAPI.dll" "$out/$rv/DetailConverter/RevitAPIUI.dll"
  cp "$root/deploy/DetailConverter.addin" "$out/$rv/"
done
cp "$root/deploy/install.ps1" "$root/deploy/README-install.txt" "$out/"
(cd "$out" && zip -qr "$root/artifacts/DetailConverter-$version.zip" .)
echo "Created artifacts/DetailConverter-$version.zip"
