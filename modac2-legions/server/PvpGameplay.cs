using MODAC2.WorldCraft;

namespace MODAC2.Server;

/// <summary>
/// Fights between players by Kingsland's rules (<see cref="PvpRules"/>, <c>content/pvp.json</c>): a selected player can be
/// attacked outside a duel where the rules allow it (kingdom against kingdom in a conflict zone, by default; never in a town's
/// safe zone); a kill costs the fallen no vitae and is announced when kingdoms fought. Contested territories: a kingdom whose
/// members hold a contested zone alone takes it, everyone hears, and its members online gain experience. <c>@pvp</c> says the
/// rules and where you stand, <c>@territories</c> who holds what. With --dev, <c>@pledge KINGDOM</c> pledges anywhere and
/// <c>@goto ZONE</c> goes to a conflict zone (test aids).
/// </summary>
internal sealed partial class GameServer
{
    private PvpRules? _pvp;
    private PvpRules Pvp => _pvp ??= PvpRules.Load(Path.Combine(AppContext.BaseDirectory, "content", "pvp.json"), Events.Towns,
        problem => Log.Warn("PvP rules: " + problem));

    private sealed class Territory { public string Holder = ""; public string Claimant = ""; public float Since; }
    private readonly Dictionary<string, Territory> _territories = new(StringComparer.OrdinalIgnoreCase);
    private float _nextTerritoryCheck;

    /// <summary>An attack on a selected player outside a duel. True when the target was a player (whatever happened).</summary>
    private bool TryAttackPlayer(Connection client, SavedCharacter character, uint skill, out bool attacked)
    {
        attacked = false;
        var foeClient = _clients.Values.FirstOrDefault(c => c != client && c.Playing?.Id == client.Target && c.SceneReady);
        if (foeClient?.Playing is not { } foe || !client.Visible.Contains(foe.Id)) return false;
        if (foe.Health == 0) { client.Attacking = false; client.Send(Script2002.Chat($"{foe.Name} is already down.")); return true; }
        var a = Position(character); var d = Position(foe);
        var safe = CraftRegionAt(a, CraftRegionKind.Safe) ?? CraftRegionAt(d, CraftRegionKind.Safe);
        if (Pvp.WhyNot((character.Name, character.Kingdom, a.Cell, a.X, a.Y), (foe.Name, foe.Kingdom, d.Cell, d.X, d.Y),
            safe?.Name, CraftRegionAt(a, CraftRegionKind.Conflict) is not null, CraftRegionAt(d, CraftRegionKind.Conflict) is not null) is { } why)
        { client.Attacking = false; client.Send(Script2002.Chat(why)); return true; }
        var mode = WeaponMode(character);
        var behavior = skill != 0 && _world?.Population.Skills.TryGetValue(skill, out var active) == true && active.Behavior != 0 ? active.Behavior : BasicBehavior(mode);
        var spell = StoryFor(client, character, skill, mode, ref behavior);
        var range = skill == 0 && spell is not null ? Math.Max(3f, spell.Range)
            : _world?.Population.Skills.TryGetValue(skill, out var definition) == true ? Math.Max(3f, definition.Range) : 3f;
        if (WorldPopulation.Distance(a, d) > range)
        { client.Send(Script2002.Chat($"{foe.Name} is out of range.")); client.Attacking = false; return true; }
        if (_world?.Population.Animations.Supports(Appearance.Find(character.Species, character.Sex)!.Visual, mode, behavior) != true)
        { client.Attacking = false; client.Send(Script2002.Chat("Equip a weapon that supports this attack before using it.")); return true; }
        client.NextAttack = Elapsed + AttackInterval(character);
        if (client.CombatMode != mode) SetPlayerMode(client, mode);
        if (spell is null) BroadcastPlayer(client, AttackStory(character, ++client.BehaviorStamp, behavior, foe.Id, skill));
        attacked = true;
        var ratings = CombatRatings(mode);
        var hits = CombatRules.PlayerHitsPlayer(character, foe, ratings.Attack, ratings.Defense);
        var critical = hits && RollCritical(false);
        // A blow that lands is worked out before it is shown, so the attack's story can carry its number (0.4.67, see
        // CombatPresentation.WriteHooks): the game tells it in its own line and floats it once.
        uint damage = 0;
        if (hits)
        {
            var normal = EffectDamage(character.Effects, BalancedPlayerDamage((uint)(8 + character.Level * 2 + (skill == 0 ? 0 : character.Skills.GetValueOrDefault(skill) * 3)) + CraftWeaponBonus(character)));
            var full = critical ? CriticalHits.Damage(normal) : normal;
            // After armour, on Kingsland's curve at the striker's level, in whole points (KingslandScale).
            var dealt = WeaponBlow(character, ArmourRule.Reduce(full, ArmourOf(foe)), MainHand(character));
            damage = KingslandScale.Points(foe.Health, dealt);
        }
        var carried = spell is not null && damage > 0 && CarriesHealth(spell);
        if (spell is not null)
            BroadcastPlayer(client, SpellStory(character.Id, character.Instance, ++client.BehaviorStamp, behavior, foe.Id, spell, SpellResult(hits, critical), MainWeaponId(character),
                carried ? -KingslandScale.Floating(damage) : 0));
        if (!hits)
        {
            client.Send(Script2002.Chat($"Your attack misses {foe.Name}.", 2));
            foeClient.Send(Script2002.Chat($"{character.Name} misses you.", 2));
        }
        else
        {
            foe.Health -= damage;
            if (!carried) ShowPlayerDamage(foeClient, character.Id, -KingslandScale.Floating(damage));
            Script2002.SendVitals(foeClient, foe);
            client.Send(Script2002.Selection(foe.Id, foe.Health, foe.HealthCap, foe.Vigor, foe.VigorCap));
            client.Send(Script2002.Chat($"{(critical ? "Critical hit! " : "")}You hit {foe.Name} for {KingslandScale.Shown(damage)} damage.", 2));
            foeClient.Send(Script2002.Chat($"{character.Name} {(critical ? "critically hits" : "hits")} you for {KingslandScale.Shown(damage)} damage.", 2));
            _positionsChanged = true;
        }
        if (skill == 0) StrikeOffhandPlayer(client, character, foeClient, healthFloor: 0);
        if (foe.Health > 0) return true;
        client.Attacking = false;
        KillPlayer(foeClient, foe, character.Name, vitae: false);
        client.Send(Script2002.Chat($"You have slain {foe.Name}.", 8));
        var zone = Pvp.ConflictAt(d.Cell, d.X, d.Y);
        if (zone is not null && character.Kingdom.Length > 0 && foe.Kingdom.Length > 0)
        {
            AnnounceToAll($"[Kingsland] {character.Name} of the {character.Kingdom} has slain {foe.Name} of the {foe.Kingdom} in {zone.Name}.");
            if (!character.Kingdom.Equals(foe.Kingdom, StringComparison.OrdinalIgnoreCase))
            { AwardKingdomPoints(client, character, KingdomContent.KingdomKill, $"{foe.Name} of the {foe.Kingdom} slain"); _characters.Save(); }
        }
        Log.Info($"PvP: {character.Name} slew {foe.Name}{(zone is null ? "" : $" in {zone.Name}")}.");
        return true;
    }

    /// <summary>Every two seconds: who holds the contested zones.</summary>
    private void TickTerritories(float elapsed)
    {
        if (elapsed < _nextTerritoryCheck) return;
        _nextTerritoryCheck = elapsed + 2;
        foreach (var zone in Pvp.ConflictZones.Where(z => z.Contested))
        {
            if (!_territories.TryGetValue(zone.Name, out var territory)) _territories[zone.Name] = territory = new Territory();
            // Only those of the shrines' level (none since 1 December 2026: KingdomContent.ShrineLevel 0) and more take or hold a territory (KingdomGameplay.cs).
            var inside = _clients.Values.Where(c => c.SceneReady && c.Playing is { Health: > 0 } p && p.Level >= ShrineLevel && Position(p) is var at && Pvp.ConflictAt(at.Cell, at.X, at.Y) == zone).ToList();
            var kingdoms = inside.Select(c => c.Playing!.Kingdom).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            // Held alone: one kingdom's members there, and nobody else (nobody of another kingdom, nobody unpledged).
            var alone = kingdoms.Count == 1 && kingdoms[0].Length > 0 ? kingdoms[0] : "";
            if (alone.Length == 0 || alone.Equals(territory.Holder, StringComparison.OrdinalIgnoreCase)) { territory.Claimant = ""; continue; }
            if (!alone.Equals(territory.Claimant, StringComparison.OrdinalIgnoreCase))
            {
                territory.Claimant = alone; territory.Since = elapsed;
                foreach (var c in inside)
                    c.Send(Script2002.Chat($"The {alone} begins to take {zone.Name}: hold it, with nobody else here, for {Pvp.ClaimSeconds:0} seconds.", 8));
                continue;
            }
            if (elapsed - territory.Since < Pvp.ClaimSeconds) continue;
            var before = territory.Holder;
            territory.Holder = alone; territory.Claimant = "";
            AnnounceToAll($"[Kingsland] The {alone} has taken {zone.Name}{(before.Length > 0 ? $" from the {before}" : "")}!");
            Log.Info($"Territory: the {alone} took {zone.Name}{(before.Length > 0 ? $" from the {before}" : "")}.");
            SaveTerritories(); RedressFort(zone.Name, alone); // kept across restarts; its fort's stone is the new holder's (KingdomGameplay.cs)
            foreach (var member in _clients.Values.Where(c => c.SceneReady && c.Playing is { } p && p.Kingdom.Equals(alone, StringComparison.OrdinalIgnoreCase)))
            {
                var p = member.Playing!;
                var span = PlayerProgression.ForNumber(p.Level + 1).Experience - PlayerProgression.ForNumber(p.Level).Experience;
                var reward = (uint)Math.Clamp((decimal)span * (decimal)Pvp.ClaimRewardPercent / 100m, 1, 1_000_000);
                AwardKingdomPoints(member, p, KingdomContent.Claim, $"your kingdom took {zone.Name}");
                var gained = AwardExperience(member, p, reward); // what was given, worn items' bonus included
                member.Send(Script2002.Chat($"Your kingdom holds {zone.Name}: you gain {gained} experience.", 8));
            }
        }
    }

    private bool HandlePvpCommand(Connection client, string text)
    {
        if (client.Playing is not { } character) return false;
        var command = text.Trim();
        var words = command.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (command.Equals("@pvp", StringComparison.OrdinalIgnoreCase))
        {
            var rule = Pvp.Rule switch
            {
                PvpRules.Kind.Kingdoms => "members of different kingdoms fight each other inside the conflict zones; elsewhere, agreed duels",
                PvpRules.Kind.Free => "anyone may attack anyone inside the conflict zones; elsewhere, agreed duels",
                PvpRules.Kind.Full => "anyone may attack anyone outside the safe zones",
                _ => "agreed duels only (@duel NAME)"
            };
            var at = Position(character);
            string Where(PvpRules.Zone z)
            {
                var (dx, dy) = OutdoorGrid.IsOutdoor(at.Cell) ? Towards(at, z) : (0f, 0f);
                var far = MathF.Sqrt(dx * dx + dy * dy);
                return far < 1 ? z.Name : $"{z.Name}, {(far >= 1000 ? $"{far / 1000:0.0} km" : $"{far:0} m")} {Compass(dx, dy)}";
            }
            client.Send(Script2002.Chat($"Fights between players: {rule}. Safe zones: {string.Join(", ", Pvp.SafeZones.Select(z => $"{z.Name} ({z.Metres:0} m)"))}. " +
                                        $"Conflict zones: {(Pvp.ConflictZones.Count == 0 ? "none" : string.Join("; ", Pvp.ConflictZones.Select(Where)))}. " +
                                        "A death at another player's hands costs no vitae.", 8));
            var safeName = CraftRegionAt(at, CraftRegionKind.Safe)?.Name ?? Pvp.SafeAt(at.Cell, at.X, at.Y)?.Name;
            var conflictName = CraftRegionAt(at, CraftRegionKind.Conflict)?.Name ?? Pvp.ConflictAt(at.Cell, at.X, at.Y)?.Name;
            var here = safeName is not null ? $"You are in the safe zone of {safeName}."
                : conflictName is not null ? $"You are in {conflictName}: a conflict zone." : "";
            if (here.Length > 0) client.Send(Script2002.Chat(here, 8));
            return true;
        }
        if (command.Equals("@territories", StringComparison.OrdinalIgnoreCase))
        {
            var contested = Pvp.ConflictZones.Where(z => z.Contested).ToList();
            if (contested.Count == 0) { client.Send(Script2002.Chat("No territory is contested in this world.", 8)); return true; }
            foreach (var zone in contested)
            {
                var t = _territories.GetValueOrDefault(zone.Name);
                client.Send(Script2002.Chat($"{zone.Name}: {(t is { Holder.Length: > 0 } ? $"held by the {t.Holder}" : "held by no kingdom")}" +
                                            (t is { Claimant.Length: > 0 } ? $"; the {t.Claimant} is taking it ({Math.Max(0, Pvp.ClaimSeconds - (Elapsed - t.Since)):0} s left)" : "") +
                                            $". A kingdom takes it by holding it alone for {Pvp.ClaimSeconds:0} s.", 8));
            }
            return true;
        }
        // Test aid (--dev): @pledge KINGDOM pledges to that kingdom wherever you stand.
        if (DevFor(client) && words.Length == 2 && words[0].Equals("@pledge", StringComparison.OrdinalIgnoreCase) &&
            Kingdoms.FirstOrDefault(k => k.Equals(words[1], StringComparison.OrdinalIgnoreCase)) is { } kingdom)
        {
            character.Kingdom = kingdom;
            _characters.Save();
            client.Send(Script2002.Chat($"You pledge yourself to the {kingdom} (development aid).", 8));
            return true;
        }
        return false;
    }

    /// <summary>Test aid (--dev, from @goto): the middle of a conflict zone, on the ground. False when no zone has that name.</summary>
    private bool GoToZone(Connection client, string name)
    {
        if (Pvp.ConflictZones.FirstOrDefault(z => z.Name.Contains(name, StringComparison.OrdinalIgnoreCase)) is not { } zone || _world is null) return false;
        var middle = new Placement(zone.Cell, zone.X, zone.Y, zone.Z, 0); // its town's height: the field's ground, not a treetop
        var ground = _world.Population.Surfaces.NearestGround(middle) ?? middle;
        Relocate(client, ground);
        client.Send(Script2002.Chat($"You travel to {zone.Name} (development aid).", 8));
        return true;
    }

    private static (float Dx, float Dy) Towards(Placement from, PvpRules.Zone to)
    {
        var dx = to.X - from.X + ((int)(to.Cell >> 24) - (int)(from.Cell >> 24)) * OutdoorGrid.Block;
        var dy = to.Y - from.Y + ((int)((to.Cell >> 16) & 255) - (int)((from.Cell >> 16) & 255)) * OutdoorGrid.Block;
        return (dx, dy);
    }

    private static string Compass(float dx, float dy)
    {
        var angle = (MathF.Atan2(dx, dy) * 180 / MathF.PI + 360) % 360;
        string[] names = ["north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west"];
        return names[(int)MathF.Round(angle / 45) % 8];
    }
}
