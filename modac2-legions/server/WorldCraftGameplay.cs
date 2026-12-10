using System.Text.Json;
using AC2RE.Definitions;
using MODAC2.WorldCraft;

namespace MODAC2.Server;

internal sealed partial class GameServer
{
    /// <summary>The world's World Craft document: content\world-craft.json beside the server, or a world's own (--world-craft FILE,
    /// the Server Tool's worlds, 0.5.4).</summary>
    private readonly string _craftPath;
    private string CraftPath => _craftPath;
    private readonly string _craftRuntime;
    private CraftDocument _craft = new();
    private Dictionary<ulong, WorldActor> _craftTemplates = new();
    private DateTime _craftStamp;
    private float _nextCraftPoll;
    private Task? _craftTerrain;

    private static CraftActor CraftRecord(WorldActor a) => new() {
        Id = $"{a.Id:X16}", TemplateId = $"{a.Id:X16}", Name = a.Name.Length > 0 ? a.Name : $"Object {a.Entity:X8}",
        Kind = a.IsCreature ? "Enemy" : a.IsNpc ? "NPC" : a.IsPortal ? "Portal" : a.IsLifestone ? "Lifestone" : "Prop",
        Cell = $"{a.At.Cell:X8}", X = a.At.X, Y = a.At.Y, Z = a.At.Z, Heading = a.At.Heading, Scale = a.Scale,
        Level = a.Level, Health = Math.Max(1, a.Maximum), Damage = a.Damage, Experience = a.Xp, Perception = a.Perception,
        Leash = a.Homesick, RespawnSeconds = a.RespawnSeconds, Description = a.Description, ChestTemplate = a.Type == ChestType,
        Lines = a.Topics.Where(t => t.Length is > 0 and <= 1000 && !t.Any(char.IsControl)).Take(40).ToList() };

    private void ActivateWorldCraft()
    {
        if (_world is null) return;
        _craftTemplates = _world.Population.Actors.ToDictionary(p => p.Key, p => p.Value.CraftCopy());
        Directory.CreateDirectory(_craftRuntime);
        var catalog = Path.Combine(_craftRuntime, "catalog.json");
        File.WriteAllText(catalog + ".tmp", JsonSerializer.Serialize(_craftTemplates.Values.Select(CraftRecord).OrderBy(a => a.Name), CraftDocument.Json));
        File.Move(catalog + ".tmp", catalog, true);
        var visuals = Path.Combine(_craftRuntime, "visuals.json");
        File.WriteAllText(visuals + ".tmp", JsonSerializer.Serialize(_craftTemplates.Values.Where(a => a.Visual != 0)
            .ToDictionary(a => $"{a.Id:X16}", a => a.Visual)));
        File.Move(visuals + ".tmp", visuals, true);
        var merchantCatalog = new CraftMerchantCatalog(
            _world.Population.ItemTemplates.ToDictionary(p => p.Key, p => p.Value.Name),
            _craftTemplates.Values.Where(a => a.IsNpc && a.StoreOffers.Count != 0).ToDictionary(a => $"{a.Id:X16}", a => a.StoreOffers
                .Select(o => new CraftStockOffer(o.Definition, (uint)Math.Ceiling(o.Price), o.Remaining == uint.MaxValue ? null : o.Remaining)).ToList()),
            _world.Population.ItemTemplates.ToDictionary(p => p.Key, p => new CraftItemDetails(p.Value.Icon, p.Value.Visual,
                p.Value.DamageLow, p.Value.DamageHigh, p.Value.ArmourOverride, p.Value.UsableBy, p.Value.Text)));
        var merchants = Path.Combine(_craftRuntime, "merchant-items.json");
        File.WriteAllText(merchants + ".tmp", JsonSerializer.Serialize(merchantCatalog, CraftDocument.Json));
        File.Move(merchants + ".tmp", merchants, true);
        // The land beneath the placements, for the editor's map (written once per change of the world's data). In the
        // background, with its own readers: the world is open to players while it is written (about 1.5 s the first time).
        var gameDirectory = _world.GameDirectory;
        _craftTerrain = Task.Run(() =>
        {
            try { Log.Info(CraftTerrain.Write(gameDirectory, _craftRuntime)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            { Log.Info($"World Craft land map: not written ({ex.Message}); the map shows placements only."); }
        });
        ReloadWorldCraft();
        if (_craft.Climate.OverrideStartHour) _clockStart = WorldClock.ServerTimeAt(_craft.Climate.StartHour); // the hour the game draws (build 172)
    }

    /// <summary>
    /// World Craft's export (--craft-export, 0.5.4): the catalog was written when the world was made; this waits for the land map, so
    /// both are on disk when the program ends. True when both are there.
    /// </summary>
    internal bool FinishCraftExport()
    {
        try { _craftTerrain?.Wait(TimeSpan.FromMinutes(4)); }
        catch (AggregateException ex) { Log.Warn($"World Craft land map: {ex.InnerException?.Message}"); }
        return File.Exists(Path.Combine(_craftRuntime, "catalog.json")) && File.Exists(Path.Combine(_craftRuntime, "terrain.bin"));
    }

    private void ReloadWorldCraft()
    {
        if (_world is null) return;
        try
        {
            var next = CraftDocument.Load(CraftPath);
            var regions = next.Regions.Select(region =>
            {
                var point = region.Centre;
                var cell = point.CellId;
                if (OutdoorGrid.IsOutdoor(cell))
                {
                    if (OutdoorGrid.CellAt(cell >> 16, point.X, point.Y) != cell)
                        throw new InvalidDataException($"{region.Name}'s centre coordinates do not match its outdoor cell.");
                    if (!_world.Population.Surfaces.KnowsLandscape(cell >> 16))
                    {
                        using var cells = new DatReader(Path.Combine(_world.GameDirectory, "cell_1.dat"));
                        if (!cells.contains(new DataId((cell & 0xFFFF0000) | 0xFFFF)))
                            throw new InvalidDataException($"{region.Name}'s landblock is unavailable.");
                    }
                }
                else if (!_world.Population.Surfaces.IsRoom(cell))
                    throw new InvalidDataException($"{region.Name}'s room is unavailable.");
                return new WorldCraftRegion(region);
            }).ToArray();
            var previousEdits = _craft.Actors.ToDictionary(e => CraftActor.ParseId(e.Id));
            var nextEdits = next.Actors.ToDictionary(e => CraftActor.ParseId(e.Id));
            var replacements = new Dictionary<ulong, WorldActor?>();
            var population = _world.Population;
            foreach (var (id, edit) in nextEdits)
            {
                previousEdits.TryGetValue(id, out var previous);
                if (previous is not null && JsonSerializer.Serialize(edit) == JsonSerializer.Serialize(previous)) continue;
                var templateId = CraftActor.ParseId(edit.TemplateId);
                WorldActor template;
                if (edit.Role == CraftPlacementRole.GroundItem)
                {
                    if (!population.ItemTemplates.TryGetValue((uint)templateId, out var item))
                        throw new InvalidDataException($"Missing item definition {templateId:X8} for {edit.Name}.");
                    template = new WorldActor { Entity = item.Entity, Visual = item.Visual, CraftGroundItem = item };
                }
                else template = _craftTemplates.GetValueOrDefault(templateId) ?? throw new InvalidDataException($"Missing installed template {edit.TemplateId}.");
                if (id != templateId && ((id >> 32) != 0x8140FC00 || _craftTemplates.ContainsKey(id)))
                    throw new InvalidDataException("New placements must use the editor's reserved 8140FC00 namespace.");
                if (_craftTemplates.ContainsKey(id) && id != templateId) throw new InvalidDataException("A placement cannot replace another template identity.");
                if (!edit.Enabled) { replacements.Add(id, null); continue; }
                var actor = template.CraftCopy(); actor.Id = id;
                actor.At = actor.SpawnAt = new(edit.Point.CellId, edit.X, edit.Y, edit.Z, edit.Heading);
                var half = edit.Heading * MathF.PI / 255; actor.Orientation = [MathF.Cos(half), 0, 0, -MathF.Sin(half)];
                actor.Name = edit.Name; actor.NativeName = null; actor.Scale = edit.Scale;
                actor.Maximum = actor.Health = edit.Health; actor.Level = edit.Level; actor.Damage = edit.Damage; actor.Xp = edit.Experience;
                if (actor.Type == ChestType) actor.Health = 0;
                if (edit.Role == CraftPlacementRole.Chest && actor.Type != ChestType)
                    throw new InvalidDataException($"{edit.Name} needs a treasure chest template.");
                if (edit.Loot is { } loot)
                {
                    if (!actor.IsCreature && actor.Type != ChestType) throw new InvalidDataException($"{edit.Name} cannot contain loot.");
                    if (loot.Any(definition => !population.ItemTemplates.ContainsKey(definition)))
                        throw new InvalidDataException($"{edit.Name} contains an item this world does not have.");
                    actor.CraftLoot = loot.ToArray();
                }
                actor.Perception = edit.Perception; actor.Homesick = edit.Leash; actor.Description = edit.Description;
                actor.RespawnSeconds = edit.RespawnSeconds;
                actor.CraftPerson = edit.Role == CraftPlacementRole.Person;
                actor.CraftSign = edit.Role == CraftPlacementRole.Sign;
                if (actor.CraftSign && (actor.IsCreature || actor.IsNpc || actor.IsPortal || actor.IsLifestone))
                    throw new InvalidDataException($"{edit.Name} needs a scenery prop template.");
                if (actor.CraftPerson)
                {
                    if (!actor.IsNpc) throw new InvalidDataException($"{edit.Name} needs an NPC template.");
                    actor.StoreTemplate = 0; actor.StoreOffers.Clear(); actor.Topics.Clear();
                    actor.CraftMerchant = false; actor.RebuiltNpc = false; actor.NpcRole = "";
                }
                if (edit.PortalDestination is { } point)
                {
                    if (!actor.IsPortal) throw new InvalidDataException($"{edit.Name}'s template is not a portal.");
                    var destination = new Placement(point.CellId, point.X, point.Y, point.Z, point.Heading);
                    if (!_world.Population.Surfaces.CanLandPortal(destination, _world.GameDirectory))
                        throw new InvalidDataException($"{edit.Name}'s destination must be within 3 metres of a standing surface in its cell.");
                    actor.Destination = destination;
                    actor.HallExits = null;
                }
                if (edit.MerchantStock is { } stock)
                {
                    if (!actor.IsNpc) throw new InvalidDataException($"{edit.Name}'s template is not an NPC.");
                    actor.CraftMerchant = stock.Count != 0;
                    actor.StoreOffers = new();
                    foreach (var offer in stock)
                    {
                        if (!_world.Population.ItemTemplates.TryGetValue(offer.Definition, out var item))
                            throw new InvalidDataException($"{edit.Name} cannot sell unavailable item {offer.Definition:X8}.");
                        actor.StoreOffers.Add(new StoreOffer(offer.Definition, offer.Price, item.Name, offer.Quantity ?? uint.MaxValue));
                    }
                    if (previous is { Enabled: true, MerchantStock: { } priorStock } && priorStock.SequenceEqual(stock) &&
                        _world.Population.Actors.TryGetValue(id, out var priorMerchant)) actor.StoreOffers = new(priorMerchant.StoreOffers);
                }
                if (edit.Lines is { Count: > 0 }) actor.Topics = new(edit.Lines);
                actor.Attacker = 0; actor.RespawnAt = 0; actor.StunnedUntil = 0; actor.NextAttack = 0;
                replacements.Add(id, actor);
            }
            WorldActor? PendingActor(ulong id) => replacements.TryGetValue(id, out var pending) ? pending :
                previousEdits.ContainsKey(id) && !nextEdits.ContainsKey(id) ? _craftTemplates.GetValueOrDefault(id) : population.Actors.GetValueOrDefault(id);
            var quests = new List<HuntQuest>();
            foreach (var quest in next.Quests ?? [])
            {
                var giver = PendingActor(CraftActor.ParseId(quest.Giver));
                var target = _craftTemplates.GetValueOrDefault(CraftActor.ParseId(quest.Target));
                if (giver is not { IsNpc: true } || target is not { IsCreature: true })
                    throw new InvalidDataException($"{quest.Title} needs a placed NPC giver and a creature template from this world.");
                if (population.HuntQuests.Any(q => q.Id == quest.Id && q.CraftGiver == 0))
                    throw new InvalidDataException($"{quest.Title} uses a quest ID already present in this world.");
                if (quest.RewardItem != 0 && !population.ItemTemplates.ContainsKey(quest.RewardItem))
                    throw new InvalidDataException($"{quest.Title} uses an item this world does not have.");
                quests.Add(new HuntQuest(quest.Id, WorldPopulation.NpcIdentity(giver), quest.Title, quest.Text, quest.Count, quest.Level,
                    0, 0, 0, 0, quest.Experience, [target.Entity], RewardItem: quest.RewardItem, Once: quest.Once) { CraftGiver = giver.Id });
            }
            // Build and validate everything before touching the running population.
            var changed = previousEdits.Keys.Where(id => !nextEdits.ContainsKey(id)).Concat(replacements.Keys);
            foreach (var id in changed)
            {
                var old = population.Actors.GetValueOrDefault(id);
                var replacement = replacements.TryGetValue(id, out var edited) ? edited : _craftTemplates.GetValueOrDefault(id)?.CraftCopy();
                var oldGround = _craftGround.GetValueOrDefault(id);
                if (replacement?.Type != ChestType || old?.Type != ChestType) RemoveCorpseLoot(id);
                foreach (var client in _clients.Values)
                {
                    if (client.ShopWindowVendor == id) CloseShopWindow(client, tell: false);
                    if (client.ShopActor == id) { client.ShopActor = 0; client.ShopExpiresAt = 0; }
                    if (client.Visible.Remove(id)) client.Send(DestroyObject(id));
                }
                population.Remove(id);
                if (replacement?.Type == ChestType)
                {
                    replacement.Health = 0;
                    if (!_chests.ContainsKey(id)) _chests[id] = (1, replacement.Level, 0);
                }
                else _chests.Remove(id);
                if (replacement?.CraftGroundItem is not null)
                {
                    if (oldGround.Actor is not null)
                    {
                        var instance = oldGround.Actor.Instance;
                        replacement.Instance = oldGround.AvailableAt > 0 ? instance : instance == ushort.MaxValue ? (ushort)1 : (ushort)(instance + 1);
                    }
                    _craftGround[id] = (replacement, oldGround.AvailableAt);
                    if (oldGround.AvailableAt > 0) continue;
                }
                else _craftGround.Remove(id);
                if (replacement is not null) population.Add(replacement);
            }
            _craft = next;
            _craftRegions = regions;
            population.HuntQuests.RemoveAll(q => q.CraftGiver != 0);
            population.HuntQuests.AddRange(quests);
            _craftStamp = File.Exists(CraftPath) ? File.GetLastWriteTimeUtc(CraftPath) : default;
            foreach (var client in _clients.Values) RefreshScene(client);
            CraftApplied(true, $"{_craft.Actors.Count} placement edits, {_craft.PlayerStarts.Count} species starts, {regions.Length} regions and {quests.Count} authored quests applied.");
            Log.Info($"World craft: {_craft.Actors.Count} overrides, {_craft.PlayerStarts.Count} species start points loaded" +
                     (CraftPath == Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "content", "world-craft.json")) ? "" : $" from {CraftPath}") +
                     ". Native sky edits apply in the client archive.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidDataException or OverflowException)
        {
            Log.Warn($"World craft rejected; previous world retained: {e.Message}");
            CraftApplied(false, $"Not applied: {e.Message} The world keeps its previous edits.");
        }
    }

    /// <summary>
    /// The receipt World Craft's Update world waits for (0.5.4, your "add an update button to the server it's attached to, so the game world is
    /// live with its changes"): which saved document the running world applied (its write time), when, and whether it took it.
    /// </summary>
    private void CraftApplied(bool applied, string message)
    {
        try
        {
            Directory.CreateDirectory(_craftRuntime);
            var path = Path.Combine(_craftRuntime, "craft-applied.json");
            var stamp = File.Exists(CraftPath) ? File.GetLastWriteTimeUtc(CraftPath).Ticks : 0;
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(new { Stamp = stamp, At = DateTime.UtcNow, Applied = applied, Message = message }));
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Info($"World Craft receipt not written: {e.Message}"); }
    }

    private void TickWorldCraft(float elapsed)
    {
        if (_world is null || elapsed < _nextCraftPoll) return;
        _nextCraftPoll = elapsed + 2;
        var stamp = File.Exists(CraftPath) ? File.GetLastWriteTimeUtc(CraftPath) : default;
        if (stamp != _craftStamp) { _craftStamp = stamp; ReloadWorldCraft(); }
        RestockCraftItems(elapsed);
        {
            var path = Path.Combine(_craftRuntime, "players.json");
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(_clients.Values.Where(c => c.Playing is not null).Select(c => new {
                Name = c.Playing!.Name, Point = new CraftPoint { Cell = $"{Position(c.Playing).Cell:X8}", X = Position(c.Playing).X,
                    Y = Position(c.Playing).Y, Z = Position(c.Playing).Z, Heading = Position(c.Playing).Heading } }), CraftDocument.Json));
            File.Move(path + ".tmp", path, true);
        }
    }

    private Placement CraftStart(SavedCharacter c)
    {
        if (_craft.PlayerStarts.TryGetValue(c.Species.ToString(), out var at)) return new(at.CellId, at.X, at.Y, at.Z, at.Heading);
        return Appearance.Find(c.Species, c.Sex)!.Start;
    }
}
