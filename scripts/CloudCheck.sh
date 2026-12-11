#!/usr/bin/env bash
# Verify the existing Windows-targeted build and platform-neutral logic.
# This does not launch the app, access its settings or send any chat messages.
set -euo pipefail
umask 077
here="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
sdk="${DOTNET:-dotnet}"
if [[ "$sdk" == */* ]]; then sdk="$(realpath -- "$sdk")"; fi
cache="${REPLYMATE_CLOUD_CACHE:-$here/../.tooling}"
mkdir -p -- "$cache"
cache="$(cd -- "$cache" && pwd)"
mkdir -p "$cache"/{runtime,home,tmp,data,cache,http,nuget,empty-source}
chmod 700 "$cache/runtime"
export XDG_RUNTIME_DIR="$cache/runtime" XDG_DATA_HOME="$cache/data" XDG_CACHE_HOME="$cache/cache"
export HOME="$cache/home" DOTNET_CLI_HOME="$cache/home" TMPDIR="$cache/tmp"
export NUGET_PACKAGES="$cache/nuget" NUGET_HTTP_CACHE_PATH="$cache/http"
export DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
"$sdk" build "$here/src/ReplyMate/ReplyMate.csproj" -c Release -p:EnableWindowsTargeting=true --disable-build-servers --nologo
"$sdk" restore "$here/tests/CloudSmoke/CloudSmoke.csproj" --source "$cache/empty-source" --nologo
"$sdk" run --project "$here/tests/CloudSmoke/CloudSmoke.csproj" -c Release --no-restore --disable-build-servers
