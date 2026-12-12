# MOD-AC2 World Craft 3

The 3D world editor for **Asheron's Call 2: Legions** worlds: the landscape, and every prop, NPC, enemy, portal and lifestone on it.
It has World Craft 1's panels, tools and keys, pointed at the Legions world that **AC2ModL** hosts. It is a program of its own: its own
source (this folder), its own build (`..\publish-worldcraft3.ps1` → `..\dist\WorldCraft3`), its own shortcut, its own data folder
(`%LOCALAPPDATA%\AC2ModL\World Craft 3`) and its own edit lock. It does not read, write or run anything of World Craft 1.

## Opening a world

Open the **MOD-AC2 World Craft 3** desktop shortcut and choose **Edit the Legions world**, or use `--legions` on the command line.

| Opens | What it is |
|---|---|
| **The Legions world** | `%LOCALAPPDATA%\AC2ModL\servers\legions-world` (characters.json beside a dats folder). Its server writes `world-craft.json` and `editor-runtime\` there. |
| **New world…** | A project of your own from a Legions game folder, with a size and a start. Edits stay in World Craft 3 until you **Send to world…**. |
| **Open folder…** | A Legions world folder, a server folder, or a Legions game folder (portal.dat and cell_1.dat). |

- A world's land and placements are read from its game data the first time (about 15 seconds, by the Legions engine's `--craft-export`); a
  running world keeps them up to date itself. **Re-read world** reads them again.
- **Who may edit:** the first time a world is opened its admin account and password are registered (`world-admin.json` beside the world,
  the password only as a salted PBKDF2 hash); every later opening asks for them.
- **Save** writes `world-craft.json`; a running Legions world applies placements and regions within 2 seconds, and **Update world**
  (Ctrl+U) waits for its receipt (`editor-runtime\craft-applied.json`) and says so. Species starts apply to new characters.
- Species starts cover all five Legions peoples: Human, Lugian, Tumerok, **Empyrean and Drudge** (Fallen Kings had the first three).
- **P · player start:** press **P** with the mouse over the land (or the toolbar's **P · Player start**, then click the ground): every race's new
  characters start there, standing on the land as you made it and facing the way the view looks; a gold **P** marks it. **Clear P** (Starts tab)
  gives each race its original start back. A race with no start while others have one begins at the game's own start (Arwic): the Starts tab,
  Save and Save to AC2Worlds… say so. Starts under the land are lifted onto it when you save, and starts on the land follow it when you reshape it.
- The Legions world is shared with other players: saving changes it for everyone on it.

## Seeing and selecting by kind (the Show strip)

The strip at the foot of the 3D view picks out what the world holds, each kind in its own colour, with how many of it are in the landblocks drawn
round the view (the toolbar's **View** blocks):

| Chip | Outlines |
|---|---|
| **Objects** (white) | props, chests and signs |
| **Assets** (cyan) | lifestones and the world's other fixed pieces |
| **Portals** (violet) | portals |
| **NPCs** (blue) | vendors, quest givers, trainers and the other people |
| **Enemies** (red) | creatures that fight |
| **Items** (green) | items lying on the ground |

- A chip turned on draws a box round every placement of its kind and a pin above it. Both are sized for their distance from the camera, so a
  placement far off is as easy to see as one near; a click on the box or the pin selects the placement, as a click on the placement does.
- **All** (or **O**) outlines every kind at once; again turns them off.
- **Select them** (or **Ctrl+A**) selects every outlined placement in view (with nothing outlined, every placement in view); right-clicking a
  chip selects that kind alone. Move, Rotate, Scale, Remove, Duplicate and the inspector then act on all of them; click empty ground to let go.
- The outlines follow **Indoor too** and the outliner's hidden placements; the game's own scenery (the land's buildings, trees and rocks) is part
  of the land, not a placement, and is not outlined.

## Creating a portal

1. Open **Portal Creator** in the toolbar or the **Create** tab.
2. Choose a named area, town, place, or region, or search for a placed object or person. Use **Pick on the 3D map** to click the landing spot yourself.
3. Click the ground where the portal entrance should appear, then use **Save** or **Update world**.

Object and NPC destinations use the location you selected when creating the route. To change a route, right-click its portal in the Outliner and choose **Change portal destination**. The portal is saved with the world and travels with **Save to AC2Worlds**.

## Saving a world for the Legions Server Tool (AC2Worlds)

- **Save to AC2Worlds…** saves the world as it is in the editor (saved or not) in `Desktop\AC2Worlds\<its name>\`: its `world-craft.json`
  (placements, creatures, species starts, regions, quests, climate, terrain drafts) and a `world.json` that says what it is (name, when, from
  which world, counts, a note). No game data goes there, so the folder stays small. The world's own file is not touched.
- In the **Legions Server Tool**: **NEW WORLD…** lists the AC2Worlds worlds (the newest is chosen) and starts a hosted world from one;
  **LOAD WORLD…** puts one into a world it already hosts (its previous edits kept in `craft-backups`; a running world takes it within 2 seconds).
- **Load from AC2Worlds…** brings a saved world back into the editor in place of this world's edits (Undo takes it back; Save puts it in).
- A server applies placements, creatures, species starts, regions and quests. Land and the climate are the **client's**: they need
  **Put land in the game copy** (Land tab) and Apply climate on the players' game copies.
- `AC2WORLDS` in the environment points both programs at another folder.

## Land you made (the Land tab)

The game draws the land from its own `cell_1.dat`, never from the server: a world with new land (raised, lowered or painted) shows it only in a game
that has the same edits. Without them a player arrives where the land should be and finds the game's own ground there.

- **Put land in the game copy** writes this world's land into World Craft 3's copy of the Legions game (the climate's copy below; made on first use,
  about 3.6 GB). The installed game and the world's own data are never edited.
- The copy's original archive is kept as `cell_1.before-land.backup`; every install starts from it (installing again replaces the previous land,
  a world with no land edits puts the original back), and every landblock record is read back before `cell_1.dat` is replaced.
  `world-craft-3-land.json` in the copy says which world's land it holds.
- **AC2ModL: play the copy** / **AC2ModL: play the installed game** switch AC2ModL's game folder (AC2ModL must be closed); putting land in offers it too.
- Players who join your world need the same land in their game. Close the game before putting land in (its archives are open while it runs).
- `--land-install <world-craft.json> <game copy folder>` does the same from the command line.

## Climate and weather (the Climate tab)

The fog, light, rain, wind and weather live in the **client's** `portal.dat`, so **Apply climate to a Legions client copy** writes them there:

- It never edits the installed Legions game or the world's own data. On first use it makes a **copy of the Legions client** (about 3.6 GB, a minute
  or two) at `%LOCALAPPDATA%\AC2ModL\World Craft 3\Clients\Legions`.
- The copy's original archive is kept as `portal.before-climate.backup`; every apply derives from it, every record is read back before
  `portal.dat` is replaced, and turning the overrides off and applying again restores the original skies exactly.
- **OverrideSky** writes the fog, light, rain and wind into all native sky days. **DynamicWeather** adds three days made from the clear day (morning mist,
  drizzle, a storm) and rewrites the sky list with your weights. The Legions list is a clear day (50), a shower day (25) and a heavy-rain day of
  seventeen keyframes (25) that Fallen Kings does not have; it keeps its own weight here.
- To play with it, set AC2ModL's game folder to the copy. Players who join your world need the same copy to see the same sky.

## Version and build

The version (`VersionPrefix` in `WorldCraft3.csproj`) counts releases with new features; the build (`build.number`) counts every build published.
Both show in the window's title, on the toolbar's gold version button (click it for what each version brought) and in the desktop shortcut's name.
`..\publish-worldcraft3.ps1` raises the build by one; `-Version 3.2.0` also sets a new version; the shortcut of the earlier build is replaced.

## Differences from World Craft 1

- Legions, not Fallen Kings: the five Legions species, the Legions world and data, the Legions client and its sky list.
- No Kingsland password, no Server Tool, no Remastery tool, no site updater: those belong to World Craft 1's world and install. The Connection tab
  shows the local world's state, how players reach it, and the live status of www.mod-ac2.net/legions.
- Black, gold and silver, like AC2ModL.

## Not changed from World Craft 1

The 3D view, outliner, assets and prefabs, inspector, spawner, regions, quests, items and merchant stock, land and terrain export, history and
undo are World Craft 1's, retargeted. The terrain archive (Land tab) is checked by reading every record back (and, for The Ard, record by record
against the edits); the Legions game drawing it has not been seen yet.
