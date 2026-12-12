# Antares under Cabinet

What was measured in isolated prefixes while adding Auto-Tune Central 2.1.1 (December 2026), so it
can be checked again when a release changes things.

## The installer

- **Its running-app check trusts any PowerShell that exits 0.** The installer is an
  electron-builder NSIS build from before electron-builder#10442. It runs
  `powershell -C "if (Get-Command Get-CimInstance …) { exit 0 } else { exit 1 }"` and, on 0, asks
  `Get-CimInstance` whether Auto-Tune Central is running. Wine's `powershell.exe` stub runs
  nothing and exits 0 on the bundled 11.0, 9.21, 11.17 and Soda runners, so the installer sees
  the app running, cannot close it, and quits with code 2 ("Auto-Tune Central cannot be
  closed"). Measured with `/S` in a fresh prefix on the bundled runner.
- On `d2d1-dcomp-11.0-1386-p5` the stub exits 1, so the installer falls back to `tasklist` and
  installs. Disabling the stub (`WINEDLLOVERRIDES=powershell.exe=d`) also lets it install, and so
  does winetricks' `powershell`, which the entry's prefix has: with it the check runs for real and
  finds nothing running.

## The app needs a real PowerShell

- Auto-Tune Central lists installed Antares products with
  `powershell -NoProfile -NonInteractive -NoLogo -WindowStyle Hidden -ExecutionPolicy Bypass -File
  resources\getProducts.ps1 [Aa]ntares`, and runs product installers and License Support through
  `powershell -Command "Start-Process … -Wait"`. With the stub, or with it disabled, none of
  that runs.
- **The winetricks `powershell` wrapper (powershell-wrapper-for-wine 4.2.0) breaks `-File` with
  arguments.** It rejoins every token after `-File` into one argument, so pwsh looks for a script
  named `"…\getProducts.ps1" [Aa]ntares` and prints its usage. `-Command` passes through
  correctly. The 32-bit wrapper the installer uses is left in place.
- **The app also elevates through `sudo-prompt`,** which runs a bare
  `powershell.exe Start-Process -FilePath '…' -Verb runAs` through `cmd`. It does so on every start
  that finds License Support or Antares Central Services missing or stopped, and for every product
  install. pwsh 7 reads a bare first word as a script file and fails, and the app then logs "User
  did not grant permission" and quits. The wrapper handles this form.
- So `antares.sh` gives each caller the PowerShell that works for it. The app calls
  `System32\WindowsPowerShell\v1.0\powershell.exe` by full path, and that directory becomes a link
  to pwsh 7's, holding a copy of `pwsh.exe` named `powershell.exe`. `sudo-prompt` calls plain
  `powershell.exe`, which `cmd` finds first in `C:\windows\system32`, where the wrapper moves.
  The scenario runs the app's exact `getProducts.ps1` call and expects Auto-Tune Central among
  the results, and the app's first start, which installs Antares Central Services elevated, has
  to reach the signed-in Plugins page.
- **License Support is PACE's iLok service,** which the prefix's `Ilok: true` installs before the
  app runs. The app's log then reads "LicenseD version found: 5.10.5" and it installs no copy of
  its own.
- **pwsh needs a console.** Run straight under `cabinet run`, it ends silently with exit 0, or
  `-Version` fails in `ConsoleHost.Start` with a NullReferenceException. Under
  `cmd /c start /wait /min`, which gives it a console as the app's and installer's child
  processes have, it runs and returns its exit code.
