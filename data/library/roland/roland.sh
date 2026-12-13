"$WINE" "$CABINET_ARCHIVE" install --accept-licenses --default-answer --confirm-command

manager="$CABINET_PREFIX/drive_c/Program Files/RolandCloudManager"
if [ ! -f "$manager/Roland Cloud Manager.exe" ]; then
    echo "$CABINET_NAME's installer left no Roland Cloud Manager.exe in the prefix" >&2
    exit 1
fi

install -m644 "$(dirname "$0")/qopensslbackend.dll" "$manager/tls/qopensslbackend.dll"
