"$WINE" "$CABINET_ARCHIVE" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART

if [ ! -e "$CABINET_PREFIX/drive_c/Program Files/Common Files/VST3/sforzando.vst3" ]; then
    echo "$CABINET_NAME's installer left no sforzando.vst3 in the prefix" >&2
    exit 1
fi
