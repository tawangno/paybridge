#!/usr/bin/env bash
# Records a real run of scripts/demo.sh with the time each line was printed, for the README GIF:
#   ./scripts/record-demo.sh demo.log            # then: python tools/screenshots/make_gif.py terminal demo.log docs/images/demo.gif
# Every environment variable demo.sh reads (ENV_FILE, SKIP_UP, ...) is passed through unchanged.
# PYTHON selects the interpreter used for the timestamps (default python3).
set -euo pipefail
cd "$(dirname "$0")/.."
out="${1:?usage: scripts/record-demo.sh <timed.log>}"

shown="./scripts/demo.sh"
[[ -n "${ENV_FILE:-}" ]] && shown="ENV_FILE=$ENV_FILE $shown"
[[ "${SKIP_UP:-0}" == "1" ]] && shown="SKIP_UP=1 $shown"

{
  echo "\$ $shown"
  ./scripts/demo.sh 2>&1
} | "${PYTHON:-python3}" -u -c '
import sys, time
start = time.time()
for line in iter(sys.stdin.readline, ""):
    sys.stdout.write(f"{time.time() - start:.2f}\t{line}")
    sys.stdout.flush()
' > "$out"
echo "recorded $(wc -l < "$out") lines to $out"
