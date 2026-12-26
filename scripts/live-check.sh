#!/bin/bash
# Runs the provider contract against a real server over SFTP and WebDAV. The password is asked for, handed to the
# tests through the environment and saved nowhere. Each test works in its own new folder and deletes it.
#
#   scripts/live-check.sh storagebox u123456        Hetzner Storage Box (or u123456-sub1)
#   scripts/live-check.sh server <user> <sftp-host[:port] | -> <webdav-url | ->
#
# The result, without the password, is also written to scripts/live-check.log (ignored by git).
set -uo pipefail
cd "$(dirname "$0")/.."

case "${1:-}" in
  storagebox)
    export FILEVAULT_LIVE_USER="${2:?user name, e.g. u123456}"
    export FILEVAULT_LIVE_SFTP_HOST="$2.your-storagebox.de"
    export FILEVAULT_LIVE_WEBDAV_URL="https://$2.your-storagebox.de"
    ;;
  server)
    export FILEVAULT_LIVE_USER="${2:?user name}"
    sftp="${3:?SFTP host or -}"; webdav="${4:?WebDAV address or -}"
    if [ "$sftp" != - ]; then
      export FILEVAULT_LIVE_SFTP_HOST="${sftp%%:*}"
      case "$sftp" in *:*) export FILEVAULT_LIVE_SFTP_PORT="${sftp##*:}" ;; esac
    fi
    if [ "$webdav" != - ]; then export FILEVAULT_LIVE_WEBDAV_URL="$webdav"; fi
    ;;
  *) sed -n '2,8p' "$0"; exit 2 ;;
esac

if [ -z "${FILEVAULT_LIVE_PASSWORD:-}" ]; then
  read -r -s -p "Password for $FILEVAULT_LIVE_USER: " FILEVAULT_LIVE_PASSWORD; echo
  export FILEVAULT_LIVE_PASSWORD
fi

log=scripts/live-check.log
date "+%Y-%m-%d %H:%M" > "$log"
status=0
for name in Sftp WebDav; do
  echo "== $name" | tee -a "$log"
  dotnet test "tests/FileVault.$name.Tests/FileVault.$name.Tests.csproj" --filter TestCategory=Live --nologo \
    --logger "console;verbosity=normal" 2>&1 | grep -v 'warning' | tee -a "$log" || status=1
done
exit $status
