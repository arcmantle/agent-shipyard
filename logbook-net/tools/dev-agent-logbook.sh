#!/bin/sh
# Development entry point of the agent-logbook command.
# It has the same split as the package: a program (AgentLogbook.Tool) and a host/ folder next to it (AgentLogbook.LocalHost).
# It is a normal managed (JIT) build, not native AOT. It builds again only when a source file is newer than the last build,
# so the command always runs the current code. Build text goes to stderr, so stdout stays clean for --mcp and --json.
set -eu
root=$(cd "$(dirname "$0")/.." && pwd)
out="$root/artifacts/dev"
stamp="$out/.built"
lock="$out.lock"

stale() {
  [ -f "$stamp" ] || return 0
  [ -n "$(find "$root/src" \( -name bin -o -name obj \) -prune -o -type f \( -name '*.cs' -o -name '*.csproj' -o -name '*.json' -o -name '*.props' -o -name '*.targets' \) -newer "$stamp" -print -quit)" ]
}

if stale; then
  mkdir -p "$root/artifacts"
  # One build at a time: several agents can start the command together.
  until mkdir "$lock" 2>/dev/null; do sleep 0.2; done
  trap 'rmdir "$lock"' EXIT
  if stale; then
    log=$(mktemp)
    if dotnet build "$root/src/AgentLogbook.LocalHost" -o "$out/host" -p:UseAppHost=false --nologo -v q >"$log" 2>&1 \
      && dotnet build "$root/src/AgentLogbook.Tool" -o "$out" -p:PublishAot=false --nologo -v q >>"$log" 2>&1; then
      # Both builds share the obj folders of the libraries, so each build removes the library files of the other.
      # The program folder has the libraries after the second build; the host needs them too.
      for lib in "$out"/AgentLogbook.*; do
        [ -f "$lib" ] && [ ! -e "$out/host/$(basename "$lib")" ] && cp "$lib" "$out/host/"
      done
      touch "$stamp"
    else
      cat "$log" >&2
      rm -f "$log"
      exit 1
    fi
    rm -f "$log"
  fi
  rmdir "$lock"
  trap - EXIT
fi
exec "$out/AgentLogbook.Tool" "$@"
