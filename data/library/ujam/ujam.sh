"$WINE" "$CABINET_ARCHIVE" /S

if [ ! -f "$CABINET_PREFIX/drive_c/Program Files/UJAM/UJAM/UJAM.exe" ]; then
    echo "$CABINET_NAME's installer left no UJAM.exe in the prefix" >&2
    exit 1
fi

for roaming in "$CABINET_PREFIX"/drive_c/users/*/AppData/Roaming; do
    [ -d "$roaming" ] || continue
    settings="$roaming/ujamapp/settings.json"
    [ -f "$settings" ] && continue
    mkdir -p "$(dirname "$settings")"
    printf '{"serviceBasedInstallations":false}\n' > "$settings"
done
