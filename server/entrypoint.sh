#!/bin/sh
# Starts the dedicated server (docs/dedicated-server.md) with the container's arguments after the fixed ones. Without a world choice
# (--new-game, --load, --continue) it continues the newest save, or starts a new game when the data volume has none yet.
set -e

# The logs' folder, where the image links log.txt, log_actions.txt and log_dialogue.txt.
mkdir -p /data/logs

world=
for arg in "$@"; do
    case "$arg" in
        --new-game|--load|--continue) world=given ;;
    esac
done

if [ -z "$world" ]; then
    if [ -n "$(find /data/save -mindepth 1 -maxdepth 1 -type d 2>/dev/null | head -n 1)" ]; then
        set -- "$@" --continue
    else
        set -- "$@" --new-game
    fi
fi

exec /opt/meitou/MeitouClient --server --no-gpu --listen 27015 "$@"
