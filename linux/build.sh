#!/bin/sh
set -eu

root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
cd "$root"

if [ "$#" -gt 1 ]; then
    echo "Usage: $0 [x64|arm64]" >&2
    exit 2
fi

arch=${1:-$(uname -m)}
case "$arch" in
    x64|x86_64) arch=x64 ;;
    arm64|aarch64) arch=arm64 ;;
    *) echo "Unsupported Linux architecture: $arch" >&2; exit 2 ;;
esac

version=$(dotnet msbuild ShellyDesk.csproj -nologo -getProperty:Version)
out="$root/linux/dist/linux-$arch"
archive="$root/linux/dist/ShellyDesk-$version-linux-$arch.tar.gz"
dotnet publish ShellyDesk.csproj -c Release -r "linux-$arch" --self-contained true -o "$out"
cp linux/README.md "$out/README.md"
chmod +x "$out/ShellyDesk"
tar -czf "$archive" -C "$out" .
printf '%s\n' "$archive"
