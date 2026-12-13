#!/usr/bin/env bash
# Verifies the walking skeleton through the installed packed tool, in an isolated tool folder and Shipyard data folder.
#
# 1. Startup limit: `project-identity --json` must answer within STARTUP_LIMIT_MS (default 1000) as the median of
#    STARTUP_RUNS runs, and it must start no Local API host.
# 2. Skeleton paths against real PostgreSQL (AGENT_LOGBOOK_LOCAL_PG_URL, required): the explicit `start`,
#    init, `tool resource_create`, `tool resource_show`, `tool resource_list`, capabilities, `start`, `status`, MCP stdio `resource_show`, and `stop`.
# 3. Cleanup: no Local API host process and no discovery file remain.
#
# The script fails on the first failed check. The measured startup result is printed and, in CI, written to the job summary.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
limit_ms="${STARTUP_LIMIT_MS:-1000}"
runs="${STARTUP_RUNS:-7}"
: "${AGENT_LOGBOOK_LOCAL_PG_URL:?AGENT_LOGBOOK_LOCAL_PG_URL must name a PostgreSQL database that the skeleton run may use}"

work="$(mktemp -d)"
fail() { echo "FAIL: $1" >&2; exit 1; }

export AGENT_SHIPYARD_HOME="$work/shipyard"
unset AGENT_SHIPYARD_PROJECT_IDENTITY AGENT_ISSUES_PROJECT_IDENTITY AGENT_LOGBOOK_API_URL
discovery="$AGENT_SHIPYARD_HOME/logbook/local-api.discovery.json"

host_pid() { [ -f "$discovery" ] && sed -n 's/.*"processId": *\([0-9][0-9]*\).*/\1/p' "$discovery" | head -n 1 || true; }

cleanup() {
	local status=$?
	# Stop the host through the tool; fall back to its recorded process only for a host that this run started.
	if [ -x "${tool:-}" ] && [ -f "$discovery" ]; then
		"$tool" stop >/dev/null 2>&1 || true
	fi
	local pid
	pid="$(host_pid)"
	if [ -n "$pid" ] && kill -0 "$pid" 2>/dev/null; then kill "$pid" 2>/dev/null || true; fi
	rm -rf "$work"
	exit "$status"
}
trap cleanup EXIT

feed="$work/feed"
tool_path="$work/tools"
mkdir -p "$feed"
rid="$(dotnet --info | sed -n 's/^ *RID: *//p')"
dotnet pack "$root/src/AgentLogbook.Tool/AgentLogbook.Tool.csproj" -c Release -o "$feed" --nologo -v quiet \
	-p:ToolPackageRuntimeIdentifiers="$rid" -p:RuntimeIdentifiers="$rid"
package="$(ls "$feed"/Arcmantle.AgentLogbook.[0-9]*.nupkg)"
version="$(basename "$package" .nupkg)"
version="${version#Arcmantle.AgentLogbook.}"
dotnet tool install Arcmantle.AgentLogbook --tool-path "$tool_path" --add-source "$feed" --version "$version" --ignore-failed-sources >/dev/null
tool="$tool_path/alog"

workspace="$work/workspace/Skeleton Project"
mkdir -p "$workspace"
run() { (cd "$workspace" && "$tool" "$@"); }
# A command needs a project, and the folder is in none yet. No host runs here, so the map file is written as project add writes it.
mkdir -p "$AGENT_SHIPYARD_HOME/logbook"
printf '{"projects":{"skeleton":{"paths":["%s"]}}}' "$(cd "$workspace" && pwd -P)" > "$AGENT_SHIPYARD_HOME/logbook/projects.json"

# ---- 1. Startup limit -------------------------------------------------------------------------------------------
now_ms() { perl -MTime::HiRes=time -e 'printf "%d\n", time() * 1000'; }
run project-identity --json >/dev/null # warm the disk cache; the first run is not measured
samples=()
for _ in $(seq 1 "$runs"); do
	start="$(now_ms)"
	run project-identity --json >/dev/null
	samples+=("$(( $(now_ms) - start ))")
done
median="$(printf '%s\n' "${samples[@]}" | sort -n | sed -n "$(( (runs + 1) / 2 ))p")"
summary="project-identity --json startup: median ${median} ms of ${runs} runs (${samples[*]// /, }); limit ${limit_ms} ms; package ${version}"
echo "$summary"
if [ -n "${GITHUB_STEP_SUMMARY:-}" ]; then echo "$summary" >> "$GITHUB_STEP_SUMMARY"; fi
[ "$median" -le "$limit_ms" ] || fail "startup limit exceeded: median ${median} ms > ${limit_ms} ms. The approved fallback is RID-specific ReadyToRun packages with an 'any' fallback."
[ ! -e "$discovery" ] || fail "project-identity started a Local API host"

# ---- 2. Skeleton paths ------------------------------------------------------------------------------------------
[ "$(run status --json | grep -o '"state":"[a-z]*"')" = '"state":"stopped"' ] || fail "a Local API host runs before start"

capabilities="$(run capabilities --json)"
grep -q '"help":' <<<"$capabilities" && grep -q '"schema":' <<<"$capabilities" || fail "capabilities --json lacks help or schema"
[ ! -e "$discovery" ] || fail "capabilities started a Local API host"

# A store request does not start the host: without a host it fails and names `alog start`.
no_host_status=0
no_host_stderr="$(run init --json 2>&1 >/dev/null)" || no_host_status=$?
[ "$no_host_status" = 1 ] && grep -q "alog start" <<<"$no_host_stderr" || fail "init without a host did not fail with the start message (exit $no_host_status): $no_host_stderr"
[ ! -e "$discovery" ] || fail "init started a Local API host"

# `start` starts the host. The port is a free one, so a host of the user on the default port does not clash.
start_port=$((40000 + RANDOM % 20000))
started="$(run start --port "$start_port" --json)"
grep -q '"started":true' <<<"$started" || fail "start --json printed: $started"
# The server has no project yet: project add makes it (the folder is already in the map, which is fine for the same project).
run project add skeleton "$workspace" --json >/dev/null || fail "project add skeleton failed"
init="$(run init --json)"
grep -q '"command":"init"' <<<"$init" && grep -q '"status":"ok"' <<<"$init" || fail "init --json printed: $init"
[ -f "$discovery" ] || fail "start did not write the discovery file"
pid="$(host_pid)"
[ -n "$pid" ] && kill -0 "$pid" || fail "the discovery file names no live process"
[ "$(run init --json)" = "$init" ] || fail "a repeated init changed its result"

created="$(run tool resource_create '{"request":{"resource":"entity","kind":"initiative","title":"Skeleton initiative"}}')"
reference="$(sed -n 's/.*"reference": *"\([^"]*\)".*/\1/p' <<<"$created" | head -n 1)"
[ -n "$reference" ] || fail "tool resource_create printed no reference: $created"
shown="$(run tool resource_show '{"request":{"resource":"entity","reference":"'"$reference"'"}}')"
grep -q "\"$reference\"" <<<"$shown" && grep -q 'Skeleton initiative' <<<"$shown" || fail "tool resource_show did not return the created entity: $shown"
listed="$(run tool resource_list '{"request":{"resource":"entity","kind":"initiative"}}')"
grep -q "$reference" <<<"$listed" || fail "tool resource_list did not return the created entity: $listed"

# MCP stdio uses the running host and reads the same entity.
# The input stays open until the answer to request 2 arrives (at most 120 seconds), so no fixed wait decides the result.
mcp_in="$work/mcp.in"
mcp_out="$work/mcp.out"
mkfifo "$mcp_in"
: >"$mcp_out"
(cd "$workspace" && "$tool" --mcp <"$mcp_in" >"$mcp_out") &
mcp_pid=$!
exec 3>"$mcp_in"
printf '%s\n' '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"verify","version":"1"}}}' \
	'{"jsonrpc":"2.0","method":"notifications/initialized"}' \
	'{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"resource_show","arguments":{"request":{"resource":"entity","reference":"'"$reference"'"}}}}' >&3
for _ in $(seq 1 600); do
	grep -q '"id":2' "$mcp_out" && break
	kill -0 "$mcp_pid" 2>/dev/null || break
	sleep 0.2
done
exec 3>&-
mcp_status=0
wait "$mcp_pid" || mcp_status=$?
mcp_output="$(cat "$mcp_out")"
[ "$mcp_status" = 0 ] || fail "--mcp exited with $mcp_status: $mcp_output"
grep -q "$reference" <<<"$mcp_output" && grep -q 'Skeleton initiative' <<<"$mcp_output" || fail "MCP resource_show did not return the created entity: $mcp_output"
[ "$(host_pid)" = "$pid" ] || fail "MCP started a second Local API host"

# A removed command (the daemon is replaced by the Local API host) is not a command of the tool and fails explicitly.
removed_status=0
removed_stdout="$(run daemon --json 2>"$work/unported.err")" || removed_status=$?
[ "$removed_status" = 1 ] && [ -z "$removed_stdout" ] && grep -q "unknown command 'daemon'" "$work/unported.err" \
	|| fail "a removed command was not rejected explicitly (exit $removed_status): $(cat "$work/unported.err")"

[ "$(run status --json | grep -o '"state":"[a-z]*"')" = '"state":"running"' ] || fail "status is not running"

# ---- 3. Cleanup -------------------------------------------------------------------------------------------------
run stop >/dev/null
[ ! -e "$discovery" ] || fail "stop left the discovery file"
for _ in $(seq 1 50); do kill -0 "$pid" 2>/dev/null || break; sleep 0.2; done
if kill -0 "$pid" 2>/dev/null; then fail "the Local API host process $pid still runs after stop"; fi

echo "OK: walking skeleton verified through the packed Arcmantle.AgentLogbook $version"
