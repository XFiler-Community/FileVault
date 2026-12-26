#!/bin/bash
# Runs the provider contract against a real server over SFTP and WebDAV, or a real S3 bucket. The password (or secret
# key) is asked for, handed to the tests through the environment and saved nowhere. Each test works in its own new
# folder and deletes it.
#
#   scripts/live-check.sh storagebox u123456        Hetzner Storage Box (or u123456-sub1)
#   scripts/live-check.sh server <user> <sftp-host[:port] | -> <webdav-url | ->
#   scripts/live-check.sh s3 <endpoint> <bucket> <access-key-id> [region] [path]
#       the region is "auto" on Cloudflare R2, else us-east-1 by default; "path" for path-style addresses (MinIO)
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
  s3)
    export FILEVAULT_LIVE_S3_ENDPOINT="${2:?endpoint, e.g. https://<account>.r2.cloudflarestorage.com}"
    export FILEVAULT_LIVE_S3_BUCKET="${3:?bucket}"
    export FILEVAULT_LIVE_USER="${4:?access key ID}"
    case "$2" in *.r2.cloudflarestorage.com*) region=auto ;; *) region=us-east-1 ;; esac
    export FILEVAULT_LIVE_S3_REGION="${5:-$region}"
    if [ "${6:-}" = path ]; then export FILEVAULT_LIVE_S3_PATH_STYLE=1; fi
    names=S3
    ;;
  *) sed -n '2,11p' "$0"; exit 2 ;;
esac

if [ -z "${FILEVAULT_LIVE_PASSWORD:-}" ]; then
  read -r -s -p "Password for $FILEVAULT_LIVE_USER: " FILEVAULT_LIVE_PASSWORD; echo
  export FILEVAULT_LIVE_PASSWORD
fi

log=scripts/live-check.log
date "+%Y-%m-%d %H:%M" > "$log"
status=0
for name in ${names:-Sftp WebDav}; do
  echo "== $name" | tee -a "$log"
  dotnet test "tests/FileVault.$name.Tests/FileVault.$name.Tests.csproj" --filter TestCategory=Live --nologo \
    --logger "console;verbosity=normal" 2>&1 | grep -v 'warning' | tee -a "$log" || status=1
done
exit $status
