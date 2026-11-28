#!/bin/bash
# Launches Library (Engine + Dashboard) on a Mac as it is: your data is left exactly as it was.
# Double-click in Finder, or run ./Launch-Library.command. Press Ctrl+C (or close the window) to stop the app.
# The Dashboard opens in your browser and, unless Settings > Network turns it off, phones, TVs and tablets on
# your home network can open it too. The Engine stays on this computer only.
#
# Optional settings (for a throwaway test copy, never needed for normal use):
#   TUVIMA_CONFIG_DIR, TUVIMA_ENGINE_PORT, TUVIMA_NO_BROWSER=1
set -euo pipefail

cd "$(dirname "$0")"
repo="$(pwd)"

fail() {
    echo
    echo "  $1"
    echo
    exit 1
}

# A double-clicked script does not see the Terminal's settings, so find the tools here.
if [ -x "$HOME/.dotnet/dotnet" ]; then
    export DOTNET_ROOT="$HOME/.dotnet"
    PATH="$HOME/.dotnet:$PATH"
fi
brew_prefix="${HOMEBREW_PREFIX:-/opt/homebrew}"
# ffmpeg-full comes first: the plain ffmpeg formula cannot convert HDR video or draw subtitles.
PATH="$brew_prefix/opt/ffmpeg-full/bin:$PATH:$brew_prefix/bin"
export PATH
if [ -z "${TESSDATA_PREFIX:-}" ] && [ -d "$brew_prefix/share/tessdata" ]; then
    export TESSDATA_PREFIX="$brew_prefix/share/tessdata"
fi

command -v dotnet >/dev/null 2>&1 || fail "The .NET SDK was not found. Install the version named in global.json."
command -v ffmpeg >/dev/null 2>&1 || echo "  Note: FFmpeg was not found (brew install ffmpeg-full). Video features will be off."

engine_port="${TUVIMA_ENGINE_PORT:-61495}"
engine_url="http://localhost:$engine_port"
export TUVIMA_CONFIG_DIR="${TUVIMA_CONFIG_DIR:-$repo/config}"
export ASPNETCORE_ENVIRONMENT=Development
export DOTNET_ENVIRONMENT=Development
log_dir="$repo/logs"
mkdir -p "$log_dir"

if curl -s -o /dev/null --max-time 2 "$engine_url/health/live"; then
    fail "Something is already answering at $engine_url. Stop that copy of Library first."
fi

echo
echo "  Library - launching (data untouched)"
echo
dotnet restore MediaEngine.slnx --verbosity quiet
dotnet build src/MediaEngine.Api/MediaEngine.Api.csproj --no-restore --verbosity quiet
dotnet build src/MediaEngine.Web/MediaEngine.Web.csproj --no-restore --verbosity quiet

engine_pid=""
dashboard_pid=""
stop_app() {
    trap - EXIT INT TERM HUP
    for pid in $dashboard_pid $engine_pid; do
        kill "$pid" 2>/dev/null || true
    done
    wait 2>/dev/null || true
}
trap stop_app EXIT
trap 'exit 0' INT TERM HUP

# Waits up to $3 seconds for a started program to print the address it listens on.
wait_for_address() {
    local pid="$1" log="$2" seconds="$3" waited=0
    while [ "$waited" -lt "$seconds" ]; do
        kill -0 "$pid" 2>/dev/null || return 1
        grep -q "Now listening on: " "$log" && return 0
        sleep 1
        waited=$((waited + 1))
    done
    return 1
}

engine_log="$log_dir/mac-run-engine.log"
dotnet src/MediaEngine.Api/bin/Debug/net10.0/MediaEngine.Api.dll --urls "$engine_url" >"$engine_log" 2>&1 &
engine_pid=$!
wait_for_address "$engine_pid" "$engine_log" 90 || { tail -n 60 "$engine_log"; fail "The Engine did not start. See $engine_log"; }

# The Dashboard decides where it listens from config/network.json (Settings > Network), so no address is set here.
dashboard_log="$log_dir/mac-run-dashboard.log"
env -u ASPNETCORE_URLS TUVIMA_ENGINE_URL="$engine_url" \
    dotnet src/MediaEngine.Web/bin/Debug/net10.0/MediaEngine.Web.dll >"$dashboard_log" 2>&1 &
dashboard_pid=$!
wait_for_address "$dashboard_pid" "$dashboard_log" 300 || { tail -n 60 "$dashboard_log"; fail "The Dashboard did not start. See $dashboard_log"; }

dashboard_port="$(sed -n 's/.*Now listening on: http:\/\/[^ ]*:\([0-9][0-9]*\).*/\1/p' "$dashboard_log" | head -n 1)"
dashboard_url="http://localhost:${dashboard_port:-5016}"

echo
echo "  Library is ready."
echo "  Engine:    $engine_url (this computer only)"
echo "  Dashboard: $dashboard_url"
echo "  Logs:      $log_dir"
echo "  Press Ctrl+C to stop both."
echo
if [ "${TUVIMA_NO_BROWSER:-}" != "1" ]; then
    open "$dashboard_url"
fi

while kill -0 "$engine_pid" 2>/dev/null && kill -0 "$dashboard_pid" 2>/dev/null; do
    sleep 1
done
fail "Library stopped unexpectedly. See the logs in $log_dir"
