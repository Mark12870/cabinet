---
name: gui-shot
description: Capture and inspect Cabinet's installed GTK4/libadwaita GUI. Use to confirm a GUI change visually or to see what a page shows.
---

# Capture a GUI screenshot

Use the script with the current installed Flatpak. Build and toolbox setup are documented by
the existing repository procedures and the script header.

```sh
scripts/gui-shot.sh About about.png
scripts/gui-shot.sh Prefixes/<existing-name> prefix.png
scripts/gui-shot.sh Library/<existing-name> library.png
```

The valid top-level pages are `Library`, `Prefixes`, `Runners`, `Doctor`, and `About`. The
`Prefixes/<existing-name>` and `Library/<existing-name>` forms capture a named row's page.

Close any obsolete Cabinet window before running: the script reuses an open window.

The capture is done when it shows exactly what the user's words ask for, read zoomed into the
region they named: something to remove is gone, not restyled. A successful exit alone is not
sufficient.

## Iterating on GUI code

Rebuild only the GUI into a copy of the installed `/app` and point the script at it; each round
takes seconds instead of a Flatpak build:

```sh
app=$CLAUDE_JOB_DIR/tmp/app
cp -a "$(flatpak info --user --show-location io.github.mark12870.cabinet)/files" "$app"
dotnet publish src/Cabinet.Gui -c Release -o "$app/lib/cabinet-gui"
CABINET_GUI_APP_PATH="$app" scripts/gui-shot.sh Library library.png
```

Repeat only the `dotnet publish` and the capture. The final confirmation is still against the
installed Flatpak.
