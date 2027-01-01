#!/bin/bash
# Drives the real app image in a browser, with a fake Discord, a throwaway MySQL and live WSDOT data.
# Usage: tests/browser/run.sh [folder for screenshots]
set -euo pipefail
cd "$(dirname "$0")/../.."
shots=$(realpath -m "${1:-/tmp/dotnotify-shots}"); mkdir -p "$shots"
net=dotnotify-test_default
pw=mcr.microsoft.com/playwright:v1.55.0-noble
tmp=$(mktemp -d); chmod 755 "$tmp"
trap 'docker rm -f dotnotify-ui >/dev/null 2>&1; rm -rf "$tmp" 2>/dev/null || true' EXIT

docker build -q -t dotnotify:test . >/dev/null
docker build -q --target build -t dotnotify:test-build . >/dev/null
docker run --rm --user "$(id -u):$(id -g)" -e HOME=/tmp -v "$tmp:/out" --entrypoint bash dotnotify:test-build -c '
  cp -r /src /tmp/src && cd /tmp/src
  dotnet build tests/DotNotify.TestHost -c Release -o /tmp/host >/dev/null && cp /tmp/host/DotNotify.TestHost.dll /out/
  dotnet build examples/SamplePlugin -c Release -o /tmp/sample >/dev/null && cp /tmp/sample/{SamplePlugin.dll,SamplePlugin.deps.json,plugin.json} /out/'
(cd "$tmp" && python3 -m zipfile -c sample.zip SamplePlugin.dll SamplePlugin.deps.json plugin.json)
chmod 644 "$tmp"/*

docker compose -f docker-compose.test.yml up -d --wait mysql >/dev/null 2>&1
docker rm -f dotnotify-ui >/dev/null 2>&1 || true
docker run -d --name dotnotify-ui --network $net --read-only --tmpfs /tmp --tmpfs /data:uid=1654 --cap-drop ALL \
  -e DISCORD_TOKEN=x -e DISCORD_CLIENT_ID=123456789 -e DISCORD_CLIENT_SECRET=x -e OWNER_IDS=1 -e PLUGIN_UPLOAD_PASSWORD='correct horse battery' \
  -e MYSQL_HOST=mysql -e MYSQL_USER=root -e MYSQL_PASSWORD=test -e MYSQL_DATABASE="ui_$(date +%s)" -e PUBLIC_URL=http://dotnotify-ui:8080 \
  -v "$tmp/DotNotify.TestHost.dll:/test/DotNotify.TestHost.dll:ro" \
  -e DOTNET_STARTUP_HOOKS=/test/DotNotify.TestHost.dll -e ASPNETCORE_HOSTINGSTARTUPASSEMBLIES=DotNotify.TestHost dotnotify:test >/dev/null

docker run --rm --network $net --ipc host --user "$(id -u):$(id -g)" -e HOME=/tmp -v "$PWD/tests/browser:/t:ro" -v "$tmp:/files:ro" -v "$shots:/shots" -w /tmp $pw \
  bash -c 'mkdir w && cd w && npm init -y >/dev/null && npm i --no-audit --no-fund playwright@1.55.0 >/dev/null 2>&1 && cp /t/dashboard.mjs . && node dashboard.mjs' \
  || { docker logs dotnotify-ui 2>&1 | tail -40; exit 1; }
if docker logs dotnotify-ui 2>&1 | grep -E '^(fail|crit):' -A4; then echo "The app logged errors."; exit 1; fi
