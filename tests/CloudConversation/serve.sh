#!/usr/bin/env bash
set -euo pipefail
here="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
p="${REPLYMATE_CLOUD_CACHE:-$(realpath "$here/../../../.tooling")}"
export XDG_RUNTIME_DIR="$p/runtime" XDG_DATA_HOME="$p/data" XDG_CACHE_HOME="$p/cache" HOME="$p/home" DOTNET_CLI_HOME="$p/home" TMPDIR="$p/tmp" NUGET_PACKAGES="$p/nuget" DOTNET_CLI_TELEMETRY_OPTOUT=1
sdk="${DOTNET:-$p/dotnet/dotnet}"
cd "$here"
port=4173
host=127.0.0.1
while [[ $# -gt 0 ]]; do
 case "$1" in
   --port) port="$2"; shift 2 ;;
   --host) host="$2"; shift 2 ;;
   *) shift ;;
 esac
done
"$sdk" restore --source "$p/empty-source" >&2
"$sdk" build --no-restore --disable-build-servers --nologo >&2
exec "$sdk" bin/Debug/net8.0/CloudConversation.dll --urls "http://$host:$port"
