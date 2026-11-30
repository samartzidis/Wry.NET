#!/usr/bin/env bash
# Run the Wry.NET UI tests on Linux under X11 (also XWayland, and WSLg on Windows). See README.md.
# Exits with the test run's exit code: 0 only if every check passed.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo="$(cd "$here/../.." && pwd)"

command -v xdotool >/dev/null || { echo "xdotool is required to send key presses (e.g. sudo apt install xdotool)" >&2; exit 2; }

# WSL with the repo on a Windows drive: build from a copy on the Linux file system. Building under
# /mnt is slow, and the Linux build would share target/, bin/ and obj/ with the Windows one.
if [[ "$repo" == /mnt/* ]]; then
    copy="${XDG_CACHE_HOME:-$HOME/.cache}/wry-net-uitests"
    echo "Copying the repo to $copy"
    mkdir -p "$copy"
    rsync -a --delete --exclude target --exclude bin --exclude obj --exclude node_modules \
        --exclude .git --exclude .vs "$repo/" "$copy/"
    repo="$copy"
fi

# xdotool needs X11; GTK must use it too, or keys sent to the X server never reach the window
export DISPLAY="${DISPLAY:-:0}"
export GDK_BACKEND=x11

cd "$repo"
echo "Building (also builds the native library with cargo)"
dotnet build tests/Wry.NET.UITests -v q -nologo

echo "Running. Do not use the keyboard or mouse until it finishes."
set +e
# Drop Mesa/EGL driver noise (common under WSLg); keep everything else
timeout 180 dotnet run --project tests/Wry.NET.UITests --no-build 2>&1 | grep -v -E "libEGL|MESA|dri2"
exit "${PIPESTATUS[0]}"
