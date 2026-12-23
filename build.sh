#!/bin/sh
# Builds in the .NET 10 SDK container; output lands in ./dist
set -e
cd "$(dirname "$0")"
docker run --rm -u "$(id -u):$(id -g)" -e HOME=/tmp -v "$PWD:/src" -w /src mcr.microsoft.com/dotnet/sdk:10.0 \
  sh -c 'dotnet build Jellyfin.Plugin.BetterJellify -c Release --nologo && mkdir -p dist && cp Jellyfin.Plugin.BetterJellify/bin/Release/net10.0/Jellyfin.Plugin.BetterJellify.dll dist/'
