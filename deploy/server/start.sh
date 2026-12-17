#!/bin/sh
set -eu
umask 077
cd "$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)"

fail() { printf '%s\n' "$*" >&2; exit 1; }
compose() { docker compose --env-file .env -f docker-compose.yml "$@"; }
read_setting() {
    awk -F= -v key="$1" '$1 == key { value = substr($0, index($0, "=") + 1); gsub(/\r/, "", value); print value; exit }' .env
}

[ "$(id -u)" = 0 ] || fail 'Run sudo sh ./start.sh so the host PostgreSQL database can be backed up.'
[ -f .env ] || fail 'The .env file is missing.'
chmod 600 .env
grep -q 'CHANGE_ME' .env && fail 'Fill POSTGRES_CONNECTION_STRING in .env before starting.'
for tool in docker sha256sum ss runuser pg_dump; do
    command -v "$tool" >/dev/null 2>&1 || fail "Required server command is missing: $tool"
done
docker info >/dev/null 2>&1 || fail 'Docker Engine is not available.'
compose config --quiet
sha256sum --check images.sha256

web_port=$(read_setting WEB_PORT)
backend_port=$(read_setting BACKEND_PORT)
backup_database=$(read_setting BACKUP_DATABASE)
backup_port=$(read_setting BACKUP_POSTGRES_PORT)
for port in "$web_port" "$backend_port" "$backup_port"; do
    case "$port" in ''|*[!0-9]*) fail 'Ports in .env must be unquoted integers.' ;; esac
    [ "$port" -gt 0 ] && [ "$port" -le 65535 ] || fail 'A port is outside the valid range.'
done
[ "$web_port" != "$backend_port" ] || fail 'WEB_PORT and BACKEND_PORT must differ.'
case "$backup_database" in ''|*[!a-zA-Z0-9_]*) fail 'BACKUP_DATABASE must contain only letters, digits and underscores.' ;; esac

check_port() {
    port=$1
    service=$2
    if ss -H -ltn | awk '{ print $4 }' | grep -q ":${port}\$"; then
        container_id=$(compose ps --status running --quiet "$service")
        [ -n "$container_id" ] || fail "Port $port is already used. Change the port in .env or check the existing service."
    fi
}
check_port "$web_port" frontend
check_port "$backend_port" backend

mkdir -p backups
backup_path="backups/${backup_database}-before-deploy-$(date -u +%Y%m%dT%H%M%SZ).dump"
printf 'Backing up host PostgreSQL database %s...\n' "$backup_database"
if ! runuser -u postgres -- pg_dump --port="$backup_port" --dbname="$backup_database" --format=custom > "$backup_path"; then
    rm -f "$backup_path"
    fail 'Database backup failed; application containers have not been started.'
fi
printf 'Backup saved: %s\n' "$backup_path"

docker load --input backend-linux-amd64.tar
docker load --input frontend-linux-amd64.tar
compose up --detach --no-build --pull never --wait --wait-timeout 120
compose ps
printf '\nApplication is ready at http://SERVER_IP:%s\n' "$web_port"
