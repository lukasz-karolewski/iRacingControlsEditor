# iRacing Controls Editor

Windows app (WinUI 3, .NET 10) for editing iRacing key, button and axis bindings, with per-car customization.

- **All cars** edits `Documents\iRacing\controls.cfg`.
- **A car** edits `Documents\iRacing\setups\<car>\controls.cfg`. Only its differences from the main bindings are
  treated as custom; everything else follows the main bindings when you save.
- **Bind…** listens for a key, button, hat or axis. Conflicts and disconnected devices are flagged.
- **Devices…** moves every binding from one device to another, for when Windows gives a wheel a new ID.
- Saving shows every change first, and copies the old files to `%LOCALAPPDATA%\iRacingControlsEditor\backups`.
  It refuses to save while the sim is running or if a file changed on disk.

If a main binding is changed inside iRacing, cars that already have a file keep the old binding and show it as custom.

## Build

From WSL: `./dev.sh test` or `./dev.sh build`. A build makes a single `.exe` and copies it to
`D:\Programs\iRacingControlsEditor` (set `INSTALL_DIR` to a WSL path to change that). The script copies the sources to
`%LOCALAPPDATA%\iRacingControlsEditorDev\work` and builds there, using the .NET SDK in
`%LOCALAPPDATA%\iRacingControlsEditorDev\sdk` if present, otherwise `dotnet.exe` from PATH.

From Windows, with the .NET 10 SDK:

    dotnet test tests/Tests.csproj
    dotnet publish src/App/App.csproj -c Release -r win-x64 -p:Platform=x64 -o dist

Set `IRACING_DIR` to an iRacing folder to also run the read-only round-trip test on real files.
Start the app with `--folder <path>` to edit a copy instead of the real folder.

## File format

Documented in `tools/iracing_cfg.py`, a standalone command-line viewer/editor. Based on
[jackhumbert/iracing-controls-cfg](https://github.com/jackhumbert/iracing-controls-cfg) and checked against real v7 and v8 files.

Not confirmed: hat up/down (inferred from left/right), buttons above 63, extra hats, and the codes of some keys
(numpad, arrows left/right, Home, End, punctuation). The app keeps such bindings but does not offer to create them,
except for hat up/down.
