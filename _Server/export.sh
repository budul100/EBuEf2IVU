#!/usr/bin/env bash
set -euo pipefail
umask 077

APPNAME="ebuef2ivu"
# Containers that write to the data folder, add further ones here if needed
CONTAINERS=("${APPNAME}-web")

TIMESTAMP=$(date +%Y%m%d_%H%M%S)
DATA_FILENAME="${APPNAME}_${TIMESTAMP}.tar.gz"

HIDRIVE_PATH="hidrive:users/budul/Backups/EBuEf2IVU"
BACKUP_DIR="/var/backups/${APPNAME}"
PROJECT_DIR="/opt/${APPNAME}"
DATA_FILE="${BACKUP_DIR}/${DATA_FILENAME}"

# Make sure rclone finds its config even without HOME (systemd, Komodo hooks)
export RCLONE_CONFIG="${RCLONE_CONFIG:-/root/.config/rclone/rclone.conf}"

PARTIAL=true
STOPPED=()

start_stopped() {
    for name in "${STOPPED[@]}"; do
        docker start "${name}" > /dev/null
    done
    STOPPED=()
}

# On any exit: restart stopped containers, remove the partial local archive
cleanup() {
    start_stopped
    if [ "${PARTIAL}" = "true" ]; then
        rm -f "${DATA_FILE}"
    fi
}
trap cleanup EXIT

# No data folder yet (first deploy): nothing to protect, do not block the deploy
if [ ! -d "${PROJECT_DIR}/data" ]; then
    echo "WARNING: ${PROJECT_DIR}/data does not exist, skipping backup"
    PARTIAL=false
    exit 0
fi

mkdir -p "${BACKUP_DIR}"

echo "=== Running data backup ==="

# Several files are written together, so archive the data while the container is stopped
for name in "${CONTAINERS[@]}"; do
    if [ "$(docker inspect -f '{{.State.Running}}' "${name}" 2>/dev/null || echo false)" = "true" ]; then
        docker stop "${name}" > /dev/null
        STOPPED+=("${name}")
    fi
done

tar -czf "${DATA_FILE}" -C "${PROJECT_DIR}" data
start_stopped

gzip -t "${DATA_FILE}"
tar -tzf "${DATA_FILE}" > /dev/null

# Archive verified, keep it locally even if the upload fails
PARTIAL=false

echo "=== Uploading to HiDrive ==="
rclone copy "${DATA_FILE}" "${HIDRIVE_PATH}/"

echo "=== Cleaning up local backups older than 7 days ==="
find "${BACKUP_DIR}" -name "${APPNAME}_*.tar.gz" -mtime +7 -delete

echo "=== Cleaning up remote backups (keep last 3) ==="
rclone lsf "${HIDRIVE_PATH}/" --files-only --include "${APPNAME}_*.tar.gz" \
    | sort \
    | head -n -3 \
    | while read -r file; do
        rclone deletefile "${HIDRIVE_PATH}/${file}"
    done

echo "=== Done: ${DATA_FILENAME} ==="
