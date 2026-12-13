work="$CABINET_WORK/unpacked"
mkdir -p "$work"
unzip -q "$CABINET_ARCHIVE" -d "$work"

installer=$(find "$work" -name '*Setup x64.exe' -print -quit)

if [ ! -f "$installer" ]; then
    echo "$CABINET_NAME's download holds no installer" >&2
    exit 1
fi

"$WINE" "$installer" /S

if [ -f "$CABINET_PREFIX/drive_c/Program Files/Bonjour/mDNSResponder.exe" ]; then
    "$WINE" sc stop "Bonjour Service" > /dev/null || true
    "$WINE" reg add 'HKLM\System\CurrentControlSet\Services\Bonjour Service' /v Start /t REG_DWORD /d 4 /f
fi

if [ ! -e "$CABINET_PREFIX/drive_c/Program Files/Common Files/VST3/$CABINET_NAME VST3.vst3" ]; then
    echo "$CABINET_NAME's installer left no $CABINET_NAME VST3.vst3 in the prefix" >&2
    exit 1
fi
