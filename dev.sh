#!/usr/bin/env bash
# Build from WSL with the Windows .NET SDK. Usage: ./dev.sh test | build
# build makes the single-file release exe and copies it to INSTALL_DIR if that is set
# in .env or the environment (see .env.example).
# Sources are mirrored to the Windows disk because the XAML compiler is unreliable on \\wsl$ paths.
set -euo pipefail
cd "$(dirname "$0")"
install="${INSTALL_DIR:-}"
if [ -z "$install" ] && [ -f .env ]; then
  # Read as plain text, not sourced, so Windows paths need no quoting.
  install=$(sed -n 's/^INSTALL_DIR=//p' .env | tail -1 | tr -d '\r"')
fi
case "$install" in [A-Za-z]:*) install=$(wslpath -u "$install") ;; esac
win=$(cd /mnt/c && powershell.exe -NoProfile -Command '[Environment]::GetFolderPath("LocalApplicationData")' | tr -d '\r')
dev="$(wslpath "$win")/iRacingControlsEditorDev"
dotnet="$dev/sdk/dotnet.exe"
[ -x "$dotnet" ] || dotnet=dotnet.exe
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false
export WSLENV="${WSLENV:-}:DOTNET_CLI_TELEMETRY_OPTOUT:DOTNET_NOLOGO:DOTNET_GENERATE_ASPNET_CERTIFICATE"
mkdir -p "$dev/work"
rsync -a --delete --exclude .git --exclude .env --exclude bin --exclude obj --exclude dist ./ "$dev/work/"
cd "$dev/work"
case "${1:-build}" in
  test) "$dotnet" test tests/Tests.csproj --nologo ;;
  build)
    "$dotnet" publish src/App/App.csproj -c Release -r win-x64 -p:Platform=x64 --nologo -v q -o dist
    echo "Built $(wslpath -w dist/iRacingControlsEditor.exe)"
    [ -n "$install" ] || exit 0
    mkdir -p "$install"
    cp dist/iRacingControlsEditor.exe "$install/" || { echo "Could not copy to $install. Is the app still open?" >&2; exit 1; }
    echo "Installed $(wslpath -w "$install/iRacingControlsEditor.exe")" ;;
  *) echo "usage: $0 test|build" >&2; exit 2 ;;
esac
