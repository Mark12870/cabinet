"$WINE" "$CABINET_ARCHIVE" /S

if [ ! -f "$CABINET_PREFIX/drive_c/Program Files/Complete Access Hub/Complete Access Hub.exe" ]; then
    echo "$CABINET_NAME's installer left no Complete Access Hub.exe in the prefix" >&2
    exit 1
fi
