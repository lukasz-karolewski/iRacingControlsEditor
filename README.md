# iRacing Controls Editor

Windows app (WinUI 3, .NET 10) for editing iRacing key, button and axis bindings, with per-car customization.

It edits iRacing's control profiles (2026 Season 3 and later), in `Documents\iRacing\profiles\controls\<profile>`.
Older iRacing versions used `controls.cfg` and `setups\<car>\controls.cfg`, which this app no longer touches.

- **All cars** edits the `Baseline` profile.
- **A group** holds bindings shared by several cars, such as GT3, and becomes a profile with the group's name once it
  has a binding of its own. Saving also makes it the
  default profile of the group's cars in iRacing (`[ControlProfiles]` in `app.ini`), so iRacing loads it by itself. A
  different profile you chose for a car in iRacing, including `Baseline`, is left alone. A car is in at most one group. Which cars are in a group is stored in
  `Documents\iRacing\controls-editor-groups.json`. Common ones (GT3, GT4, Trucks…) are there from the start.
  "Visor tear-offs (no wipers)" holds the cars without a windshield, so one button can work the wipers or the tear-off,
  whichever the car has. iRacing gives every car without a windshield tear-offs; cars that are unclear were left out.
- **A car** with bindings of its own gets a profile with the car's name, such as "Formula Vee". If iRacing
  already has a profile named after the car's folder, that one is used.
- Profiles are full copies. Only differences are treated as custom; the rest follows the group, then the main bindings,
  when you save. Other profiles made in iRacing are left alone; add a group with the same name to edit one here.
- **Bind…** listens for a key, button, hat or axis. If something else already uses that input, you can
  replace it or use it for both.
- **Search** finds controls by name or key. With the cursor in the box, press a wheel button to see what it does.
- **Devices…** moves every binding from one device to another, for when Windows gives a wheel a new ID.
  Bindings whose input is already used on the new device are listed and stay where they are.
- Saving shows every change first, and copies the old files to `%LOCALAPPDATA%\iRacingControlsEditor\backups`.
  It refuses to save while the sim is running or if a file changed on disk.

If a binding in `Baseline` is changed inside iRacing, the other profiles keep the old one and show it as custom.
Deleting or renaming a group leaves its old profile in iRacing; delete it there.

## Build

From WSL: `./dev.sh test` or `./dev.sh build`. A build makes a single `.exe`. To also have it copied
somewhere handy, copy `.env.example` to `.env` and set `INSTALL_DIR`. The script copies the sources to
`%LOCALAPPDATA%\iRacingControlsEditorDev\work` and builds there, using the .NET SDK in
`%LOCALAPPDATA%\iRacingControlsEditorDev\sdk` if present, otherwise `dotnet.exe` from PATH.

From Windows, with the .NET 10 SDK:

    dotnet test tests/Tests.csproj
    dotnet publish src/App/App.csproj -c Release -r win-x64 -p:Platform=x64 -o dist

Set `IRACING_DIR` to an iRacing folder to also run the read-only round-trip test on real files.
Start the app with `--folder <path>` to edit a copy instead of the real folder.

## Car names

`src/Core/cars.json` maps iRacing's car folders to names and default groups. Cars that are missing from it show their
folder name. See `THIRD-PARTY.md` for its sources.

## File format

Documented in `tools/iracing_cfg.py`, a standalone command-line viewer/editor. Based on
[jackhumbert/iracing-controls-cfg](https://github.com/jackhumbert/iracing-controls-cfg) and checked against real v7 and v8 files.

Not confirmed: hat up/down (inferred from left/right), buttons above 63, extra hats, and the codes of some keys
(numpad, arrows left/right, Home, End, punctuation). The app keeps such bindings but does not offer to create them,
except for hat up/down.
