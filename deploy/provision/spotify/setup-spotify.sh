#!/usr/bin/env bash
# Prepares this console for the Spotify source. Run as the desktop user (mmack), not root. Safe to re-run.
#
#   deploy/provision/spotify/setup-spotify.sh                  install files; touches no sound
#   deploy/provision/spotify/setup-spotify.sh --restart-audio  also restart PipeWire, so the virtual device
#                                                              appears. Interrupts ALL audio for a few
#                                                              seconds, including RotaryPhone calls.
#   deploy/provision/spotify/setup-spotify.sh --remove         undo everything
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
conf="$HOME/.config/pipewire/pipewire.conf.d/60-spotify-sink.conf"
units="$HOME/.config/systemd/user"

if [ "$(id -u)" = 0 ]; then
  echo "Run this as the desktop user, not root: Soloist and PipeWire belong to that user." >&2
  exit 1
fi

case "${1:-}" in
  --remove)
    systemctl --user disable --now soloist.service soloist-update.timer 2>/dev/null || true
    rm -f "$conf" "$units"/soloist.service "$units"/soloist-update.service "$units"/soloist-update.timer \
      "$HOME/.local/bin/soloist" "$HOME/.local/bin/soloist-update"
    systemctl --user daemon-reload
    echo "Removed. The virtual device goes away when PipeWire next restarts."
    echo "The saved API key and Spotify session are still in ~/.local/share/soloist; delete that folder to forget them."
    exit 0 ;;
  ""|--restart-audio) ;;
  *) echo "Unknown option: $1" >&2; exit 2 ;;
esac

install -D -m 644 "$here/60-spotify-sink.conf" "$conf"
install -D -m 755 "$here/soloist-update" "$HOME/.local/bin/soloist-update"
for unit in soloist.service soloist-update.service soloist-update.timer; do
  install -D -m 644 "$here/$unit" "$units/$unit"
done
systemctl --user daemon-reload
"$HOME/.local/bin/soloist-update"
systemctl --user enable --now soloist-update.timer

if [ "${1:-}" = "--restart-audio" ]; then
  systemctl --user restart pipewire.service
  sleep 3
fi

echo
if pactl list short sinks 2>/dev/null | grep -q spotify_sink; then
  echo "The Spotify sound device is ready."
else
  echo "Still to do: the Spotify sound device appears when PipeWire restarts (--restart-audio, or a reboot)."
  echo "After that, restart radio-api."
fi
echo "Then, once:"
echo "  ~/.local/bin/soloist setup-api-key          paste the key from the Spotify developer dashboard"
echo "  systemctl --user enable --now soloist       start the player now and at every login"
