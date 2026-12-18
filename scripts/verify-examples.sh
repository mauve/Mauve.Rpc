#!/usr/bin/env bash
# Builds and runs the loopback examples, then checks the output that each README promises.
# Run from any directory after `dotnet restore Mauve.Rpc.slnx`.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"

fail() {
    echo "Example verification failed: $*" >&2
    exit 1
}

run() {
    local name="$1"
    shift
    local output
    output="$(timeout 120 dotnet run -c Release --no-restore --project "examples/$name" 2>&1)" \
        || fail "$name exited with an error:"$'\n'"$output"
    for expected in "$@"; do
        grep -qF -- "$expected" <<<"$output" || fail "$name output lacks '$expected':"$'\n'"$output"
    done
    echo "Passed: $name"
}

run 01-MessageFraming "body text: Hello, RPC" "A truncated frame was rejected."
run 02-IncrementalParsing "Status: Completed; payload bytes seen: 11."
run 03-RequestResponse "/hello -> 200 hello" "/missing -> 404"
run 04-Bidirectional "first asked: second answers /from-first" "second asked: first answers /from-second"
run 05-LongRunning "Cancel response: 201" "Final status: 200, notifications: 2"
run 06-GeneratedBindings "Sum: 42" "Artifact: release.zip" "Remote error status: 500"
run 07-Tracing "Handler received traceparent 00-" "Response status 200"
run 08-UnixSockets "Status 200 over unix://"

echo "Example verification complete."
