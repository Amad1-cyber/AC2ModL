# AC2ModL: Asheron's Call 2 Legions

Source for the Legions world at [www.mod-ac2.net/legions](https://www.mod-ac2.net/legions/): the AC2ModL launcher, the world engine it runs, the Legions Server Tool, the World Craft 3 editor, and the Legions pages and lobby of the site.

The programs themselves (the same files the site offers) are on the [Releases](../../releases) page.

## Layout

| Folder | What it is | Version |
| --- | --- | --- |
| `publish.ps1`, `AC2ModL/` | The AC2ModL launcher (WPF, .NET 10, Windows) | 1.7.0 build 17 |
| `modac2-legions/` | The Legions world engine (MOD-AC2S server, .NET 10) | 1.0.9 build 245 |
| `LegionsServerTool/` | The Legions Server Tool: hosts a Legions world of your own, with your own rules (WPF, .NET 10) | 1.1.0 build 2 |
| `WorldCraft3/` | MOD-AC2 World Craft 3: the 3D editor for a Legions world on your own PC (WPF, .NET 10); see its `README.md` | 3.3.0 build 7 |
| `legions-site/` | Legions lobby (Cloudflare Durable Object) and the `/legions/` web pages | as on the site on 11 December 2026 |

### modac2-legions

- `server/` is the game server: 182 C# files plus `content/*.json` (the world, quests, dungeons, combat, and so on).
- `shared/` is the World Craft library used by the server.
- `ui/` holds the files shared between the server and the launcher UI.
- `third_party/ac2re/` is AC2RE (MIT, see `LICENSE.txt` inside), which supplies the packet and message definitions.
- `src/MODAC2.csproj` is kept because the server project reads the version number from it. The MOD-AC2S launcher sources that normally sit beside it are not part of the Legions engine folder.

## Building

Launcher:

```powershell
.\publish.ps1
```

World engine:

```powershell
dotnet build modac2-legions\server\MODAC2.Server.csproj -c Release -r win-x64 --self-contained false -o modac2-legions\build\server
```

The launcher expects the engine build at `%LOCALAPPDATA%\AC2ModL\servers\modac2-legions\build\server\MODAC2.Server.exe`.

Legions Server Tool (its download carries an engine build in a `server` folder beside the program):

```powershell
dotnet publish LegionsServerTool\LegionsServerTool.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o dist\LegionsServerTool
```

World Craft 3 (it builds against `modac2-legions\shared` and AC2RE beside it in this repository):

```powershell
dotnet publish WorldCraft3\WorldCraft3.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o dist\WorldCraft3
```

## Releasing through the site

The launcher reads `https://www.mod-ac2.net/legions/update.json` (source: `legions-site/public/legions/update.json`). A release is four files in the site's `/legions/` folder:

- `AC2ModL.exe`: the published launcher. Its file version must be `<version>.<build>` as named in `update.json`.
- `legions-world-engine.zip`: the engine's build folder zipped with `MODAC2.Server.exe` at the top level (no DAT files, no world data).
- `update.json`: version, build, notes, and the size and SHA-256 of both downloads (`engine.version` is the engine's file version, e.g. `1.0.9.223`).
- `restoration.json`: the restoration list the page and the launcher show.

From launcher 1.7.0 on, an installed engine older than `engine.version` is offered as UPDATE WORLD; the world has to be stopped first.

## Not included

- Game client files and DAT archives (they belong to the game, not this project).
- The live world's data folder (`legions-world`: characters, accounts, logs).
- Build outputs (`bin`, `obj`, `build`, `dist`) and the published `AC2ModL.exe`.
- The site's main Worker (the code that routes `/legions/b` and `/legions/status`); only the Legions lobby object and the static pages were in `legions-site`.

## Notes

- Files are stored byte for byte as they were on the PC (`.gitattributes` turns off line-ending conversion).
- The join codes in the source (`legions-open-world-2026`, `kingsland-open-world-2026`) are public by design and are documented as such in the code.
- `modac2-legions/server/MODAC2.Server.csproj` has one damaged line (`content` followed by a line break and `emoved-props.json`). It is a harmless duplicate of the `removed-props.json` entry above it and was left as found.
