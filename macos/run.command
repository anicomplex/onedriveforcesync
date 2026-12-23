#!/bin/bash
set -euo pipefail
TASK_DIR="$(cd "$(dirname "$0")" && pwd)"
TASK_APP="$TASK_DIR/dist/OneDrive Force Sync.app"
if [[ ! -d "$TASK_APP" ]]; then
    "$TASK_DIR/build.sh"
fi
open "$TASK_APP"
