"$WINE" "$CABINET_ARCHIVE" /S

if [ ! -f "$CABINET_PREFIX/drive_c/Program Files/Auto-Tune Central/Auto-Tune Central.exe" ]; then
    echo "$CABINET_NAME's installer left no Auto-Tune Central.exe in the prefix" >&2
    exit 1
fi

system32="$CABINET_PREFIX/drive_c/windows/system32"
windows_powershell="$system32/WindowsPowerShell/v1.0"
pwsh="$CABINET_PREFIX/drive_c/Program Files/PowerShell/7"
if [ ! -L "$windows_powershell" ]; then
    mv "$windows_powershell/powershell.exe" "$system32/powershell.exe"
    rm -rf "$windows_powershell"
    ln -s "../../../Program Files/PowerShell/7" "$windows_powershell"
fi
cp "$pwsh/pwsh.exe" "$pwsh/powershell.exe"
