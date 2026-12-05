#!/bin/sh
set -eu

work=$(mktemp -d)
trap 'rm -rf -- "${work:?}"' EXIT
export XDG_DATA_HOME="$work/data"
log="$work/demo.log"

xvfb-run -a sh -euc '
    "$1" --demo >"$2" 2>&1 &
    app=$!
    trap "kill $app 2>/dev/null || true" EXIT
    for attempt in $(seq 1 30); do
        kill -0 "$app"
        if xdotool search --onlyvisible --pid "$app" --name "^Shelly Desk" >/dev/null; then exit 0; fi
        sleep 1
    done
    exit 1
' sh "$1" "$log" || { cat "$log"; exit 1; }
