#!/bin/sh
# Development entry point of the alog command.
# It has the same split as the package: a program (AgentLogbook.Tool) and a host/ folder next to it (AgentLogbook.LocalHost).
# It is a normal managed (JIT) build, not native AOT. It builds again only when a source file is newer than the last build,
# so the command always runs the current code. Build text goes to stderr, so stdout stays clean for --mcp and --json.
#
# A build goes to a staging folder and replaces artifacts/dev only when it succeeds. So artifacts/dev is always a complete build.
# The lock names its owner. A lock whose owner is gone is taken over, so a killed build never blocks the command.
# An MCP server start (--mcp) does not wait for a build that another process runs: it starts from the last complete build.
# After a build, a running Local API host of this folder that has an older build is restarted on its port. The host serves
# instruction defaults only for its own version, so an old host makes every instruction read fail. A host of another source is not touched.
set -eu
root=$(cd "$(dirname "$0")/.." && pwd)
out="$root/artifacts/dev"
stamp="$out/.built"
lock="$out.lock"
staging="$out.next.$$"
marker=""
build_pid=""

stale() {
  [ -f "$stamp" ] || return 0
  [ -n "$(find "$root/src" \( -name bin -o -name obj \) -prune -o -type f \( -name '*.cs' -o -name '*.csproj' -o -name '*.json' -o -name '*.props' -o -name '*.targets' \) -newer "$stamp" -print -quit)" ] \
    || [ -n "$(find "$root/plugin" -type f -name '*.md' -newer "$stamp" -print -quit 2>/dev/null)" ]
}

# Restarts the running Local API host when it was started from this folder and has another version than the new build.
restart_stale_host() {
  tool="$out/AgentLogbook.Tool"
  status=$("$tool" status --json 2>/dev/null) || return 0
  case "$status" in *'"state":"running"'*) ;; *) return 0 ;; esac
  running=$(printf '%s' "$status" | sed -n 's/.*"toolVersion":"\([^"]*\)".*/\1/p')
  current=$("$tool" --version 2>/dev/null) || return 0
  [ -n "$running" ] && [ "$running" != "$current" ] || return 0
  pid=$(printf '%s' "$status" | sed -n 's/.*"processId":\([0-9][0-9]*\).*/\1/p')
  port=$(printf '%s' "$status" | sed -n 's/.*"port":\([0-9][0-9]*\).*/\1/p')
  [ -n "$pid" ] && [ -n "$port" ] || return 0
  case "$(ps -o command= -p "$pid" 2>/dev/null)" in *"$root/artifacts/dev/host/"*) ;; *) return 0 ;; esac
  echo "Restarting the Local API host ($running -> $current)..." >&2
  "$tool" stop >/dev/null 2>&1 || return 0
  "$tool" start --port "$port" >/dev/null 2>&1 || echo "The Local API host did not start again. Run: alog start --port $port" >&2
}

build() {
  # The SDK comes from the global.json of the working folder. The caller can be in any repository, so the build runs in this one.
  cd "$root"
  dotnet build "$root/src/AgentLogbook.LocalHost" -o "$staging/host" -p:UseAppHost=false --nologo -v q \
    && dotnet build "$root/src/AgentLogbook.Tool" -o "$staging" -p:PublishAot=false --nologo -v q
}

cleanup() {
  [ -z "$build_pid" ] || kill "$build_pid" 2>/dev/null || true
  [ -z "$marker" ] || rm -f "$marker"
  rm -rf "$staging"
  [ ! -f "$lock/pid" ] || [ "$(cat "$lock/pid" 2>/dev/null || true)" != "$$" ] || rm -rf "$lock"
}

# True when the lock has an owner that no longer runs (or a lock that never got an owner and is old).
lock_is_dead() {
  owner=$(cat "$lock/pid" 2>/dev/null || true)
  if [ -n "$owner" ]; then
    ! kill -0 "$owner" 2>/dev/null
  else
    [ -n "$(find "$lock" -maxdepth 0 -mmin +2 -print 2>/dev/null)" ]
  fi
}

if stale; then
  # An MCP server start must not wait for a build that runs now: the host sees a silent server. A complete earlier build is used.
  if [ "${1:-}" = "--mcp" ] && [ -x "$out/AgentLogbook.Tool" ] && [ -d "$lock" ] && ! lock_is_dead; then
    exec "$out/AgentLogbook.Tool" "$@"
  fi

  mkdir -p "$root/artifacts"
  # One build at a time: several agents can start the command together.
  until mkdir "$lock" 2>/dev/null; do
    if lock_is_dead; then
      rm -rf "$lock"
    else
      sleep 0.2
    fi
  done
  echo "$$" >"$lock/pid"
  trap cleanup EXIT
  trap 'exit 1' INT TERM HUP
  if stale; then
    log=$(mktemp)
    marker=$(mktemp)
    rm -rf "$staging"
    build >"$log" 2>&1 &
    build_pid=$!
    # A spinner shows on stderr when a person watches it. A pipe (for example --mcp) gets no spinner text.
    if [ -t 2 ]; then
      i=0
      while kill -0 "$build_pid" 2>/dev/null; do
        case $((i % 4)) in 0) c='|' ;; 1) c='/' ;; 2) c='-' ;; *) c='\' ;; esac
        printf '\r%s Building alog...' "$c" >&2
        i=$((i + 1))
        sleep 0.1
      done
      printf '\r\033[K' >&2
    fi
    if wait "$build_pid"; then
      build_pid=""
      # Both builds share the obj folders of the libraries, so each build removes the library files of the other.
      # The program folder has the libraries after the second build; the host needs them too.
      for lib in "$staging"/AgentLogbook.*; do
        [ -f "$lib" ] && [ ! -e "$staging/host/$(basename "$lib")" ] && cp "$lib" "$staging/host/"
      done
      # The stamp has the time the build started, so a file that changes during the build makes the next call build again.
      touch -r "$marker" "$staging/.built"
      rm -f "$marker"
      marker=""
      # A running process keeps the files of the old folder open. The folder that it leaves is removed after the swap.
      rm -rf "$out.prev"
      [ ! -d "$out" ] || mv "$out" "$out.prev"
      mv "$staging" "$out"
      rm -rf "$out.prev"
    else
      build_pid=""
      cat "$log" >&2
      rm -f "$log"
      exit 1
    fi
    rm -f "$log"
    # An MCP server must answer the host of the agent fast, so its restart runs in the background. Other commands wait for it,
    # because they can need the host at once.
    if [ "${1:-}" = "--mcp" ]; then
      restart_stale_host </dev/null >/dev/null 2>&1 &
    else
      restart_stale_host
    fi
  fi
  cleanup
  trap - EXIT INT TERM HUP
fi

# The folder is replaced in one short step by another process. A short wait covers that step.
tries=0
until [ -x "$out/AgentLogbook.Tool" ] || [ "$tries" -ge 50 ]; do
  tries=$((tries + 1))
  sleep 0.1
done
exec "$out/AgentLogbook.Tool" "$@"
