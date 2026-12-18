#!/usr/bin/env bash
# Test the Home Assistant integration against a real Home Assistant core and a pretend TrackFerry.
set -euo pipefail
root=$(cd "$(dirname "$0")/.." && pwd)
env=${TRACKFERRY_HA_VENV:-${TMPDIR:-/tmp}/trackferry-homeassistant}
[ -x "$env/bin/python" ] || uv venv -q --python 3.14 "$env"
uv pip install -q --python "$env/bin/python" 'pytest-homeassistant-custom-component==0.13.375'
# The card is one module with no build step: at least it has to parse.
node --check "$root/custom_components/trackferry/www/trackferry-card.js"
cd "$root/tests/homeassistant"
# Home Assistant has to be imported before the test package.
PYTHONDONTWRITEBYTECODE=1 exec "$env/bin/python" -c \
  'import sys, homeassistant, pytest; sys.exit(pytest.main(["-q", "-p", "no:cacheprovider", ".", *sys.argv[1:]]))' "$@"
