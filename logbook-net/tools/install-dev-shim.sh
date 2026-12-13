#!/bin/sh
# Installs the developer shim: a small `alog` command that runs tools/dev-agent-logbook.sh of this checkout.
# The launcher builds the tool again when a source file changed, so `alog` always runs the current code.
#   tools/install-dev-shim.sh [folder]     folder: where the shim goes. Default: ~/.dotnet/tools (it is on the PATH of a .NET tool install).
# It replaces an earlier shim of this tool. It stops and changes nothing when the file is a different program.
set -eu
launcher="$(cd "$(dirname "$0")" && pwd)/dev-agent-logbook.sh"
folder="${1:-$HOME/.dotnet/tools}"
shim="$folder/alog"

if [ -e "$shim" ] && ! grep -q 'dev-agent-logbook.sh' "$shim" 2>/dev/null; then
  echo "$shim exists and is not a developer shim. Remove it first, or choose another folder." >&2
  exit 1
fi

mkdir -p "$folder"
printf '#!/bin/sh\nexec "%s" "$@"\n' "$launcher" > "$shim"
chmod +x "$shim"
echo "Installed $shim -> $launcher"
case ":$PATH:" in
  *":$folder:"*) ;;
  *) echo "Note: $folder is not on your PATH. Add it to run 'alog' from any folder." >&2 ;;
esac
