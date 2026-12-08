package="$CABINET_PREFIX/drive_c/windows/temp/d16.msi"
trap 'rm -f "$package"' EXIT
cp "$CABINET_ARCHIVE" "$package"
"$WINE" msiexec /i 'C:\windows\temp\d16.msi' /qn

product=$(printf '%s' "$CABINET_NAME" | tr -d ' ')
vst3="$CABINET_PREFIX/drive_c/Program Files/Common Files/VST3/D16 Group/$product.vst3"

if [ ! -e "$vst3" ]; then
    echo "$CABINET_NAME's installer left no $product.vst3 in the prefix" >&2
    exit 1
fi
