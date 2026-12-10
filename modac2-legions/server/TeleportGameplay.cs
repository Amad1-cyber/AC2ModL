using System.Globalization;
using System.Text.RegularExpressions;

namespace MODAC2.Server;

/// <summary>
/// The host's own teleport (0.4.54): <c>@tp PLACE</c> takes a character the host allows, and only such a character on its own
/// account, to a town, next to a person (any townsperson or NPC whose name holds PLACE), to a conflict zone, or home to the
/// lifestone it is bound to. The allowed ones are in <c>teleporters.json</c> beside the saved characters (read at every use,
/// like admins.json; never in a package or the source): "account/character", or "account/*" for every character of that
/// account. Nobody else can use it.
/// <para>
/// Map coordinates (0.4.55, your "hover an area on the map and press T, it then teleports the player there"): the 2002 game
/// draws its map itself and sends the server nothing when the map is hovered, clicked or a key is pressed over it (its script
/// library has no map package), so the server cannot see the T key. What it can do is take the coordinates the map shows
/// where you hover: <c>@tp 30.5N 5.6W</c> lands on the ground there. <c>@tp where</c> says where you stand in the same terms.
/// </para>
/// </summary>
internal sealed partial class GameServer
{
    private AdminList? _teleporters;
    private AdminList Teleporters => _teleporters ??= new AdminList(Path.Combine(Path.GetDirectoryName(_characters.FilePath)!, "teleporters.json"));

    /// <summary>
    /// The 2002 map's coordinates (0.4.55): east = (landblock x · 160 + x) / 204 − 100 and north = (landblock y · 160 + y) / 204
    /// − 100. Fitted to the 21 quest-givers whose map coordinates and world cells are both recorded (Pyrealium's placement
    /// hints; every one within 0.05), and it gives the map's own "Ruins of Old Cragstone (30.5N, 5.6W)" for that map note.
    /// </summary>
    internal const float MapUnit = 204f, MapOrigin = 100f;

    internal static (float North, float East) MapCoordinates(Placement at) =>
        ((((at.Cell >> 16) & 255) * OutdoorGrid.Block + at.Y) / MapUnit - MapOrigin, ((at.Cell >> 24) * OutdoorGrid.Block + at.X) / MapUnit - MapOrigin);

    /// <summary>The outdoor place (height 0, to be grounded) at map coordinates; null outside the world's 256 × 256 landblocks.</summary>
    internal static Placement? FromMapCoordinates(float north, float east)
    {
        var gx = (east + MapOrigin) * MapUnit; var gy = (north + MapOrigin) * MapUnit;
        const float world = 256 * OutdoorGrid.Block;
        if (!float.IsFinite(gx) || !float.IsFinite(gy) || gx < 0 || gy < 0 || gx >= world || gy >= world) return null;
        var bx = (uint)(gx / OutdoorGrid.Block); var by = (uint)(gy / OutdoorGrid.Block);
        float x = gx - bx * OutdoorGrid.Block, y = gy - by * OutdoorGrid.Block;
        return new Placement(OutdoorGrid.CellAt(bx << 8 | by, x, y), x, y, 0, 0);
    }

    /// <summary>Coordinates as the map writes them: "30.5N 5.6W", "30.5N, 5.6W", "5.6W 30.5N", "30.5 n 5.6 w".</summary>
    internal static bool TryParseMapCoordinates(string text, out float north, out float east)
    {
        north = east = 0;
        var match = Regex.Match(text.Trim(), @"^(?<a>\d{1,3}(?:\.\d+)?)\s*(?<ad>[NSEWnsew])\s*,?\s*(?<b>\d{1,3}(?:\.\d+)?)\s*(?<bd>[NSEWnsew])$");
        if (!match.Success) return false;
        float? n = null, e = null;
        foreach (var (value, direction) in new[] { (match.Groups["a"].Value, match.Groups["ad"].Value), (match.Groups["b"].Value, match.Groups["bd"].Value) })
        {
            var amount = float.Parse(value, CultureInfo.InvariantCulture);
            switch (char.ToUpperInvariant(direction[0]))
            {
                case 'N' when n is null: n = amount; break;
                case 'S' when n is null: n = -amount; break;
                case 'E' when e is null: e = amount; break;
                case 'W' when e is null: e = -amount; break;
                default: return false; // two of one kind ("30N 5S")
            }
        }
        north = n!.Value; east = e!.Value;
        return true;
    }

    internal static string FormatMapCoordinates(float north, float east) => string.Create(CultureInfo.InvariantCulture,
        $"{MathF.Abs(north):0.0}{(north < 0 ? 'S' : 'N')}, {MathF.Abs(east):0.0}{(east < 0 ? 'W' : 'E')}");

    /// <summary>A named place of the map: the game's own map notes and Kingsland's towns, in map coordinates.</summary>
    internal sealed record MapPlace(string Name, float North, float East);

    /// <summary>
    /// The map notes' position words are the map image's pixels: ten to a map unit, east to the right and north upward,
    /// (1019, 1026) at 0, 0. Fitted to the "Ruins of Old Cragstone" note (963, 1331), which the map labels 30.5N, 5.6W, and checked
    /// on the "Arwic Vault" note (1064, 1380) against its door in the world (35.4N, 4.4E).
    /// </summary>
    internal static (float North, float East) NoteCoordinates(uint x, uint y) => ((y - 1026f) / 10f, (x - 1019f) / 10.04f);

    private List<MapPlace>? _mapPlaces;
    private List<MapPlace> MapPlaces => _mapPlaces ??= BuildMapPlaces();

    private List<MapPlace> BuildMapPlaces()
    {
        var places = new List<MapPlace>();
        foreach (var (name, x, y) in _world?.Population.MapNoteRows ?? [])
        {
            // "Arwic Vault (Vault Campaign, Level 2+) (": the game adds the coordinates after the last bracket; the label is the name.
            var label = Regex.Replace(name.Replace('\n', ' '), @"\s*\([^()]*\)?\s*$", "");
            label = Regex.Replace(label, @"\s*\([^()]*\)\s*$", "").Trim();
            if (label.Length < 3 || label.StartsWith("Gateway", StringComparison.OrdinalIgnoreCase) || label.StartsWith("Ringway", StringComparison.OrdinalIgnoreCase)) continue;
            var (north, east) = NoteCoordinates(x, y);
            places.Add(new MapPlace(label, north, east));
        }
        foreach (var town in Events.Towns)
        {
            var (north, east) = MapCoordinates(new Placement(town.Cell, town.X, town.Y, town.Z, 0));
            if (OutdoorGrid.IsOutdoor(town.Cell) && !places.Any(p => p.Name.Contains(town.Name, StringComparison.OrdinalIgnoreCase)))
                places.Add(new MapPlace(town.Name, north, east));
        }
        Log.Info($"Teleport: {places.Count} named places to tell where a teleport lands (the game's map notes and the towns).");
        return places;
    }

    /// <summary>
    /// The named place nearest a spot, as a teleport's saved place tells it: "at the Ruins of Old Cragstone", "350 m north-east of
    /// Town of Arwic", "in the Arwic Mines" (a dungeon's rooms), "indoors".
    /// </summary>
    private string NearestPlace(Placement at)
    {
        if (!OutdoorGrid.IsOutdoor(at.Cell))
        {
            var block = at.Cell >> 16;
            if (_world?.Population.DungeonList.FirstOrDefault(d => d.Landblock == block) is { } dungeon) return $"in {dungeon.Name}";
            if (_world?.Population.Glyphs?.Vaults.FirstOrDefault(v => v.Entrance?.Destination is { } d && d.Cell >> 16 == block) is { } vault) return $"in {vault.PortalName}";
            // A dungeon's rooms are not on the map; a building's rooms share their landblock's frame with the land outside.
            if (WorldPopulation.DungeonLandblocks.Contains(block)) return "underground";
        }
        var (north, east) = MapCoordinates(at);
        var nearest = MapPlaces.MinBy(p => (p.North - north) * (p.North - north) + (p.East - east) * (p.East - east));
        if (nearest is null) return "";
        float dn = (nearest.North - north) * MapUnit, de = (nearest.East - east) * MapUnit;
        var metres = MathF.Sqrt(dn * dn + de * de);
        if (metres < 80) return $"at {nearest.Name}";
        var far = metres < 1000 ? $"{metres / 10:0}0 m" : string.Create(CultureInfo.InvariantCulture, $"{metres / 1000:0.0} km");
        return $"{far} {WorldEventsContent.Compass(-de, -dn)} of {nearest.Name}";
    }

    /// <summary>A place teleported to, kept first in the character's saved places (twelve at most, none twice).</summary>
    private void RememberPlace(SavedCharacter character, string to, string label, Placement landed)
    {
        character.TeleportPlaces.RemoveAll(p => p.Label.Equals(label, StringComparison.OrdinalIgnoreCase));
        character.TeleportPlaces.Insert(0, new SavedPlace { To = to, Label = label, Near = NearestPlace(landed), When = DateTimeOffset.UtcNow });
        if (character.TeleportPlaces.Count > 12) character.TeleportPlaces.RemoveRange(12, character.TeleportPlaces.Count - 12);
        _characters.Save();
    }

    private string TeleportFolder => Path.GetDirectoryName(_characters.FilePath)!;

    /// <summary>
    /// The host's Teleport window (0.4.59): <c>@tp</c> alone writes <c>teleport-dialog.json</c> beside the saved characters, where the
    /// launcher on this PC opens the window for its own account (src/TeleportDialog.cs): where you are, a box for where to go, and the
    /// saved places with the named place nearest each.
    /// </summary>
    private void AskTeleportWindow(Connection client, SavedCharacter character)
    {
        if (!System.Net.IPAddress.IsLoopback(client.Endpoint.Address)) return;
        var here = Position(character);
        var (n, e) = MapCoordinates(here);
        var request = new
        {
            account = client.Account, character = character.Name, asked = DateTimeOffset.UtcNow,
            here = OutdoorGrid.IsOutdoor(here.Cell) ? FormatMapCoordinates(n, e) : "indoors", hereNear = NearestPlace(here),
            places = character.TeleportPlaces.Select(p => new { to = p.To, label = p.Label, near = p.Near })
        };
        try
        {
            var path = Path.Combine(TeleportFolder, "teleport-dialog.json");
            File.WriteAllText(path + ".tmp", System.Text.Json.JsonSerializer.Serialize(request));
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"The Teleport window's request could not be written: {ex.Message}"); }
    }

    private float _nextTeleportOrder;

    /// <summary>Twice a second: a place chosen in the host's Teleport window (teleport-order.json), carried out as that character's @tp.</summary>
    private void TickTeleportOrders(float elapsed)
    {
        if (elapsed < _nextTeleportOrder) return;
        _nextTeleportOrder = elapsed + 0.5f;
        var path = Path.Combine(TeleportFolder, "teleport-order.json");
        if (!File.Exists(path)) return;
        string account = "", name = "", to = "";
        try
        {
            using (var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path)))
            {
                var root = document.RootElement;
                account = root.TryGetProperty("account", out var a) ? a.GetString() ?? "" : "";
                name = root.TryGetProperty("character", out var c) ? c.GetString() ?? "" : "";
                to = root.TryGetProperty("to", out var t) ? t.GetString() ?? "" : "";
            }
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return; }
        to = to.Trim();
        if (to.Length is 0 or > 80 || to.Any(char.IsControl)) return;
        var client = _clients.Values.FirstOrDefault(x => x.SceneReady && x.Playing is { } p && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                                                         x.Account.Equals(account, StringComparison.OrdinalIgnoreCase));
        if (client is null) return;
        Log.Info($"Teleport window: {name} goes to \"{to}\".");
        HandleTeleportCommand(client, "@tp " + to);
    }

    private bool HandleTeleportCommand(Connection client, string text)
    {
        var command = text.Trim();
        if (!command.StartsWith("@tp", StringComparison.OrdinalIgnoreCase) || command.Length > 3 && command[3] != ' ') return false;
        if (client.Playing is not { } character || _world is null) return true;
        if (!Teleporters.Contains($"{client.Account}/{character.Name}") && !Teleporters.Contains($"{client.Account}/*"))
        { client.Send(Script2002.Chat("Only the host's own character can teleport.")); return true; }
        var wanted = command.Length > 3 ? command[3..].Trim() : "";
        if (wanted.Length == 0)
        {
            // The saved places, numbered, with the named place nearest each; and on the host's PC the Teleport window opens.
            client.Send(Script2002.Chat("Use @tp followed by map coordinates as the map shows them where you hover (@tp 30.5N 5.6W), " +
                "a town, a person, a conflict zone, a kingdom's stones (@tp kingdom list), the Crafting Hall (@tp hall), home, or a saved place's number. @tp where says where you stand." +
                (character.TeleportPlaces.Count == 0 ? " Each place you teleport to is saved here." : " Saved places:"), 8));
            for (var i = 0; i < character.TeleportPlaces.Count; i++)
            {
                var place = character.TeleportPlaces[i];
                client.Send(Script2002.Chat($"{i + 1}. {place.Label}{(place.Near.Length > 0 ? $", {place.Near}" : "")}", 8));
            }
            AskTeleportWindow(client, character);
            return true;
        }
        // A saved place by its number (@tp 2).
        if (int.TryParse(wanted, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            if (number < 1 || number > character.TeleportPlaces.Count)
            { client.Send(Script2002.Chat(character.TeleportPlaces.Count == 0 ? "No place is saved yet." : $"Choose a saved place from 1 to {character.TeleportPlaces.Count} (@tp alone lists them).")); return true; }
            wanted = character.TeleportPlaces[number - 1].To;
        }
        if (wanted.Equals("where", StringComparison.OrdinalIgnoreCase) || wanted.Equals("here", StringComparison.OrdinalIgnoreCase))
        {
            var here = Position(character);
            var (n, e) = MapCoordinates(here);
            client.Send(Script2002.Chat(OutdoorGrid.IsOutdoor(here.Cell)
                ? $"You are at {FormatMapCoordinates(n, e)} (cell 0x{here.Cell:X8})."
                : $"You are indoors (cell 0x{here.Cell:X8}); the map's coordinates are for the open land.", 8));
            return true;
        }
        if (character.Health == 0) { client.Send(Script2002.Chat("You must be alive to teleport.")); return true; }

        if (TryParseMapCoordinates(wanted, out var north, out var east))
        {
            if (FromMapCoordinates(north, east) is not { } spot)
            {
                client.Send(Script2002.Chat("Those coordinates are outside the world: the map runs from 100.0S to 100.7N and from 100.0W to 100.7E."));
                return true;
            }
            var landing = _world.Population.Surfaces.LandscapeNear(spot with { Heading = Position(character).Heading }, _world.GameDirectory, out var read);
            if (read > 0) Log.Info($"Teleport to {FormatMapCoordinates(north, east)}: read the landscape of {read} landblock(s) from cell_1.dat.");
            if (landing is null)
            {
                client.Send(Script2002.Chat($"There is no ground to stand on at {FormatMapCoordinates(north, east)}, nor within 20 m (water, a cliff, or beyond the land)."));
                return true;
            }
            Relocate(client, landing);
            var (ln, le) = MapCoordinates(landing);
            var label = FormatMapCoordinates(ln, le);
            RememberPlace(character, label.Replace(",", ""), label, landing);
            client.Send(Script2002.Chat($"You teleport to {label}, {character.TeleportPlaces[0].Near}.", 8));
            return true;
        }
        if (TeleportToKingdomStone(client, character, wanted)) return true; // a kingdom's stone, shrine or fort (KingdomGameplay.cs)
        if (TeleportToCraftingHall(client, character, wanted)) return true; // Arwic's Crafting Hall (CraftingVocations.cs)
        if (wanted.Equals("home", StringComparison.OrdinalIgnoreCase) || wanted.Equals("lifestone", StringComparison.OrdinalIgnoreCase))
        {
            var home = character.Binding ?? Appearance.Find(character.Species, character.Sex)!.Start;
            Relocate(client, home);
            RememberPlace(character, "home", character.Binding is null ? "Starting place" : "Lifestone", home);
            client.Send(Script2002.Chat(character.Binding is null ? "You teleport to your starting place." : "You teleport to your lifestone.", 8));
            return true;
        }
        if (Events.Towns.FirstOrDefault(t => t.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase)) is { } town)
        {
            var arrival = new Placement(town.Cell, town.X, town.Y, town.Z, 0);
            var landed = _world.Population.Surfaces.NearestGround(arrival) ?? arrival;
            Relocate(client, landed);
            RememberPlace(character, town.Name, town.Name, landed);
            client.Send(Script2002.Chat($"You teleport to {town.Name}.", 8));
            return true;
        }
        if (GoToZone(client, wanted)) return true; // a conflict zone (PvpGameplay.cs), with its own word
        var from = Position(character);
        var npc = _world.Population.Actors.Values.Where(a => a.IsNpc && a.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase))
            .OrderBy(a => a.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(a => WorldPopulation.Distance(from, a.At) is var d && float.IsFinite(d) ? d : float.MaxValue).FirstOrDefault();
        if (npc is null) { client.Send(Script2002.Chat($"No place or person matches \"{wanted}\".")); return true; }
        var beside = OutdoorGrid.IsOutdoor(npc.At.Cell)
            ? OutdoorGrid.Offset(npc.At.Cell, npc.At.X, npc.At.Y, -2, 0) is var (cell, x, y) ? new Placement(cell, x, y, npc.At.Z, 64) : npc.At
            : npc.At with { X = npc.At.X - 1.5f, Heading = 64 };
        Relocate(client, beside);
        RememberPlace(character, npc.Name, npc.Name, beside);
        client.Send(Script2002.Chat($"You teleport to {npc.Name}.", 8));
        return true;
    }
}
