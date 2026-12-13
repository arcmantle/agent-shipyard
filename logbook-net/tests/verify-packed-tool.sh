#!/usr/bin/env bash
# Packs Arcmantle.AgentLogbook, installs it into an isolated tool directory,
# runs alog --version and project-identity, checks the installed commands, and uninstalls it.
# The package is a pointer package plus one native AOT package for each runtime identifier. The pack here builds only the identifier of this machine.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

feed="$work/feed"
tool_path="$work/tools"
mkdir -p "$feed"

rid="$(dotnet --info | sed -n 's/^ *RID: *//p')"
dotnet pack "$root/src/AgentLogbook.Tool/AgentLogbook.Tool.csproj" -c Release -o "$feed" --nologo -v quiet \
	-p:ToolPackageRuntimeIdentifiers="$rid" -p:RuntimeIdentifiers="$rid"

# The pointer package has a numeric version after the name. The package of a runtime identifier has the identifier first.
package="$(ls "$feed"/Arcmantle.AgentLogbook.[0-9]*.nupkg)"
version="$(basename "$package" .nupkg)"
version="${version#Arcmantle.AgentLogbook.}"
rid_package="$feed/Arcmantle.AgentLogbook.$rid.$version.nupkg"
[ -f "$rid_package" ] || { echo "FAIL: no package for $rid" >&2; exit 1; }

# The package of this machine names the command, holds the native program, and holds the managed host program in a folder next to it. It has no managed command line.
settings="$(unzip -p "$rid_package" "tools/any/$rid/DotnetToolSettings.xml")" \
	|| { echo "FAIL: package of $rid has no DotnetToolSettings.xml" >&2; exit 1; }
grep -q 'Name="alog"' <<<"$settings" \
	|| { echo "FAIL: tool command is not alog" >&2; exit 1; }
listing="$(unzip -l "$rid_package")"
grep -q "tools/any/$rid/host/AgentLogbook.LocalHost.dll" <<<"$listing" \
	|| { echo "FAIL: package has no host program" >&2; exit 1; }
if grep -q "tools/any/$rid/AgentLogbook.Cli.dll" <<<"$listing"; then
	echo "FAIL: package has a managed command line next to the native program" >&2; exit 1
fi

if grep -qE '\.(pdb|dbg|dwarf)$|\.dSYM/' <<<"$listing"; then
	echo "FAIL: package has debug symbol files" >&2; exit 1
fi

dotnet tool install Arcmantle.AgentLogbook --tool-path "$tool_path" \
	--add-source "$feed" --version "$version" --ignore-failed-sources >/dev/null

commands="$(ls "$tool_path" | grep -v '^\.store$')"
[ "$commands" = "alog" ] || { echo "FAIL: unexpected commands: $commands" >&2; exit 1; }

output="$("$tool_path/alog" --version)"
[ "$output" = "$version" ] || { echo "FAIL: --version printed '$output', expected '$version'" >&2; exit 1; }

if "$tool_path/alog" --bogus >/dev/null 2>&1; then
	echo "FAIL: unknown argument exited 0" >&2; exit 1
fi

# The metadata commands run from the packed tool: help, schema, and capabilities need no workspace, database, or API host.
tool="$tool_path/alog"
help_output="$("$tool" help project-identity)"
[ "$(head -n 1 <<<"$help_output")" = "project-identity" ] \
	|| { echo "FAIL: help project-identity did not print the command help" >&2; exit 1; }
[ "$help_output" = "$("$tool" project-identity --help)" ] \
	|| { echo "FAIL: help <command> differs from <command> --help" >&2; exit 1; }
"$tool" schema --json | grep -q '"entityKinds"' || { echo "FAIL: schema --json has no entityKinds" >&2; exit 1; }
capabilities="$("$tool" capabilities --json)"
grep -q '"help":' <<<"$capabilities" && grep -q '"schema":' <<<"$capabilities" \
	|| { echo "FAIL: capabilities --json lacks help or schema" >&2; exit 1; }
for command in schema capabilities help; do
	if stdout="$("$tool" "$command" --bogus 2>/dev/null)"; then
		echo "FAIL: $command --bogus exited 0" >&2; exit 1
	fi
	[ -z "$stdout" ] || { echo "FAIL: $command --bogus printed to stdout" >&2; exit 1; }
done
if "$tool" help nosuch >/dev/null 2>&1; then
	echo "FAIL: help for an unknown command exited 0" >&2; exit 1
fi

# project-identity reads the project map only: no PostgreSQL and no Local API host run here. The map is in a folder of this run, not in the home of the user.
export AGENT_SHIPYARD_HOME="$work/shipyard"
workspace="$work/workspace/My Project"
mkdir -p "$workspace/src"
touch "$workspace/pnpm-workspace.yaml"
echo '{"projectIdentity":"Old File"}' > "$workspace/.agent-shipyard.json"
identity() { (cd "${2:-$workspace}" && env -u AGENT_SHIPYARD_PROJECT_IDENTITY -u AGENT_ISSUES_PROJECT_IDENTITY "$tool_path/alog" project-identity --json); }
if identity >/dev/null 2>&1; then
	echo "FAIL: project-identity gave a project for a folder that is not in the project map" >&2; exit 1
fi
# project add makes the project on the server, and no host runs here, so the map file is written as the command writes it.
mkdir -p "$AGENT_SHIPYARD_HOME/logbook"
printf '{"projects":{"My Project":{"paths":["%s"]}}}' "$(cd "$workspace" && pwd -P)" > "$AGENT_SHIPYARD_HOME/logbook/projects.json"
actual="$(identity x "$workspace/src")"
case "$actual" in
	*'"identity":"My Project"'*'"source":"map"'*) ;;
	*) echo "FAIL: project-identity printed '$actual', expected My Project from the map" >&2; exit 1 ;;
esac
[ "$(cd "$workspace" && AGENT_SHIPYARD_PROJECT_IDENTITY="From Env" "$tool_path/alog" project-identity --json)" \
	= '{"command":"project-identity","identity":"From Env","source":"environment","path":null}' ] \
	|| { echo "FAIL: environment variable not applied" >&2; exit 1; }

# The installed command serves MCP over standard input and output. Standard output holds protocol messages only; no API host runs here.
mcp_output="$(cd "$workspace" && {
	printf '%s\n' '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"verify","version":"1"}}}' \
		'{"jsonrpc":"2.0","method":"notifications/initialized"}' \
		'{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}' \
		'{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"project_identity","arguments":{}}}'
	# A host keeps the input open while it waits for answers. Closing it at once ends the session before the replies.
	sleep 5
} | "$tool_path/alog" --mcp)"
[ "$(wc -l <<<"$mcp_output" | tr -d ' ')" = "3" ] || { echo "FAIL: --mcp printed an unexpected number of lines: $mcp_output" >&2; exit 1; }
grep -q "\"name\":\"agent-logbook\",\"version\":\"$version\"" <<<"$mcp_output" || { echo "FAIL: --mcp server info lacks the tool name and version" >&2; exit 1; }
grep -q '"name":"project_identity"' <<<"$mcp_output" && grep -q '"name":"resource_show"' <<<"$mcp_output" \
	|| { echo "FAIL: --mcp did not list its tools" >&2; exit 1; }
grep -q '"projectIdentity":"My Project"' <<<"$mcp_output" || { echo "FAIL: --mcp project_identity did not resolve the workspace identity" >&2; exit 1; }
if "$tool_path/alog" --mcp --bogus </dev/null >/dev/null 2>&1; then
	echo "FAIL: --mcp with an unknown argument exited 0" >&2; exit 1
fi

# The documented update flow: a newer local build replaces the installed tool. No public feed is used.
IFS=. read -r major minor patch <<<"${version%%-*}"
update_version="$major.$minor.$((patch + 1))"
update_feed="$work/update-feed"
mkdir -p "$update_feed"
dotnet pack "$root/src/AgentLogbook.Tool/AgentLogbook.Tool.csproj" -c Release -o "$update_feed" --nologo -v quiet \
	-p:ToolPackageRuntimeIdentifiers="$rid" -p:RuntimeIdentifiers="$rid" \
	-p:Version="$update_version" -p:InformationalVersion="$update_version"
dotnet tool update Arcmantle.AgentLogbook --tool-path "$tool_path" \
	--add-source "$update_feed" --version "$update_version" --ignore-failed-sources >/dev/null
output="$("$tool_path/alog" --version)"
[ "$output" = "$update_version" ] || { echo "FAIL: after update --version printed '$output', expected '$update_version'" >&2; exit 1; }

bash "$root/tests/verify-install-guide.sh"

dotnet tool uninstall Arcmantle.AgentLogbook --tool-path "$tool_path" >/dev/null
[ ! -e "$tool_path/alog" ] || { echo "FAIL: uninstall left the command" >&2; exit 1; }

echo "OK: Arcmantle.AgentLogbook $version installed, ran, and uninstalled"
