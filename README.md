# AC2ModL: Asheron's Call 2 Legions

Source for the Legions world at [www.mod-ac2.net/legions](https://www.mod-ac2.net/legions/): the AC2ModL launcher, the world engine it runs, and the Legions pages and lobby of the site.

This repository is a snapshot copied from the development PC on 9 December 2026. It was not under version control before.

## Layout

| Folder | What it is | Version at snapshot |
| --- | --- | --- |
| `publish.ps1`, `AC2ModL/` | The AC2ModL launcher (WPF, .NET 10, Windows) | 1.6.0 build 9 |
| `modac2-legions/` | The Legions world engine (MOD-AC2S server, .NET 10) | 1.0.8 build 222 |
| `legions-site/` | Legions lobby (Cloudflare Durable Object) and the `/legions/` web pages | matches launcher 1.6.0 |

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
dotnet build modac2-legions\server\MODAC2.Server.csproj -c Release
```

The launcher expects the engine build at `%LOCALAPPDATA%\AC2ModL\servers\modac2-legions\build\server\MODAC2.Server.exe`.

## Not included

- Game client files and DAT archives (they belong to the game, not this project).
- The live world's data folder (`legions-world`: characters, accounts, logs).
- Build outputs (`bin`, `obj`, `build`, `dist`) and the published `AC2ModL.exe`.
- The site's main Worker (the code that routes `/legions/b` and `/legions/status`); only the Legions lobby object and the static pages were in `legions-site`.

## Notes

- Files are stored byte for byte as they were on the PC (`.gitattributes` turns off line-ending conversion).
- The join codes in the source (`legions-open-world-2026`, `kingsland-open-world-2026`) are public by design and are documented as such in the code.
- `modac2-legions/server/MODAC2.Server.csproj` has one damaged line (`content` followed by a line break and `emoved-props.json`). It is a harmless duplicate of the `removed-props.json` entry above it and was left as found.
