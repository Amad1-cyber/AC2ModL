namespace MODAC2.Server;

internal sealed partial class GameServer
{
    // An easy first target: a creature that drops loot but cannot overwhelm a level 1 character. Its health in Kingsland's units
    // (KingslandScale: the game's 20 to 60), its damage in the game's own (a blow is scaled as it lands).
    private const uint EasyCreatureMinimumHealth = 2, EasyCreatureMaximumHealth = 6, EasyCreatureMaximumDamage = 12;
    private const float HuntArrivalDistance = 2.5f;

    /// <summary>
    /// Test aids, only with --dev. <c>@hunt</c> moves the character next to the nearest easy creature that drops
    /// loot (the starting areas have only dangerous creatures nearby); <c>@start</c> returns to the starting place;
    /// <c>@xp N</c> grants experience.
    /// </summary>
    private bool HandleDevCommand(Connection client, string text)
    {
        if (!DevFor(client) || client.Playing is not { } character) return false;
        var command = text.Trim();
        // @xp N: earn N experience, as a kill would give it.
        var words = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (HandleExcavationDevCommand(client, character, words)) return true; // @excavation [ready|portal|library|cache] (CragstoneExcavation.cs)
        if (words.Length == 2 && words[0].Equals("@xp", StringComparison.OrdinalIgnoreCase))
        {
            if (!uint.TryParse(words[1], out var amount) || amount == 0) client.Send(Script2002.Chat("Use @xp followed by a whole number, e.g. @xp 500."));
            else { var given = AwardExperience(client, character, amount, rated: false); client.Send(Script2002.Chat($"You are given {given} experience (development aid).", 8)); }
            return true;
        }
        // @qtest SPEC (MODAC2_EXP=qtest only): a standalone quest update in the layout variant SPEC (QuestJournalWire.WriteVariant), to find the 7160 layout.
        if (Experiment.Has("qtest") && words.Length == 2 && words[0].Equals("@qtest", StringComparison.OrdinalIgnoreCase))
        {
            var test = new SavedQuestJournal { Id = 0x40000009, Title = $"Test {words[1]}", Text = $"Layout {words[1]} was accepted.", Status = 0x10000000, Phase = 1, StartedAt = DateTimeOffset.UtcNow };
            client.Send(QuestJournalWire.UpdateVariant(test, words[1]));
            client.Send(Script2002.Chat($"Sent quest layout {words[1]}.", 8));
            return true;
        }
        // @creatures [METRES]: the creatures nearest the character with their distance, cell and height (to find out why the game draws none of them).
        if (words.Length is 1 or 2 && words[0].Equals("@creatures", StringComparison.OrdinalIgnoreCase) && _world is not null)
        {
            var myPlace = Position(character);
            var near = _world.Population.Actors.Values.Where(a => a.IsCreature && a.Health > 0)
                .Select(a => (Actor: a, Metres: WorldPopulation.Distance(myPlace, a.At))).OrderBy(p => p.Metres).Take(8).ToArray();
            if (words.Length == 2 && words[1].Equals("go", StringComparison.OrdinalIgnoreCase) && near.Length > 0)
            {
                var creature = near[0].Actor;
                var besideIt = OutdoorGrid.IsOutdoor(creature.At.Cell)
                    ? OutdoorGrid.Offset(creature.At.Cell, creature.At.X, creature.At.Y, -4, 0) is var (gc, gx, gy) ? new Placement(gc, gx, gy, creature.At.Z, 64) : creature.At
                    : creature.At with { X = creature.At.X - 2.5f, Heading = 64 };
                Relocate(client, OutdoorGrid.IsOutdoor(besideIt.Cell) ? _world.Population.Surfaces.NearestGround(besideIt) ?? besideIt : besideIt);
                client.Send(Script2002.Chat($"You travel beside the {creature.Name} (development aid).", 8));
                return true;
            }
            client.Send(Script2002.Chat($"You stand at cell 0x{myPlace.Cell:X8} z {myPlace.Z:0.0}. Nearest creatures: " + string.Join("; ", near.Select(p =>
                $"{p.Actor.Name} {p.Metres:0}m cell 0x{p.Actor.At.Cell:X8} z {p.Actor.At.Z:0.0}")), 8));
            return true;
        }
        // @pos: where the game itself says the character stands now (its last reported position: cell, x, y, z), against the floor the server
        // knows there (the Hovel's creatures stood 20 m above where the game's own floor was).
        if (command.Equals("@pos", StringComparison.OrdinalIgnoreCase))
        {
            var standing = Position(character);
            var floor = _world?.Population.Surfaces.Ground(standing);
            Log.Info($"@pos: {character.Name} at cell 0x{standing.Cell:X8} ({standing.X:0.00}, {standing.Y:0.00}, {standing.Z:0.00}) facing {standing.Heading}.");
            client.Send(Script2002.Chat($"You stand at cell 0x{standing.Cell:X8} ({standing.X:0.0}, {standing.Y:0.0}, {standing.Z:0.00}) facing {standing.Heading}; the server's floor there is " +
                $"{(floor is { } f && f.Cell == standing.Cell ? $"{f.Z:0.00} ({standing.Z - f.Z:+0.0;-0.0} m from you)" : "not known in that room")} (development aid).", 8));
            return true;
        }
        // @nearby [METRES]: everything that is not a creature within METRES (60), with where it came from: placed from the
        // captures, on a town's gathering grid, a portal hall, the live world (to find what does not belong somewhere).
        if (words.Length is 1 or 2 && words[0].Equals("@nearby", StringComparison.OrdinalIgnoreCase) && _world is not null)
        {
            var radius = words.Length == 2 && float.TryParse(words[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var r) ? Math.Clamp(r, 5, 2000) : 60f;
            var standing = Position(character);
            var near = _world.Population.Actors.Values.Where(a => !a.IsCreature)
                .Select(a => (Actor: a, Far: WorldPopulation.Distance(standing, a.At))).Where(x => x.Far <= radius).OrderBy(x => x.Far).ToList();
            client.Send(Script2002.Chat($"{near.Count} thing(s) other than creatures within {radius:0} m (development aid):", 8));
            foreach (var (actor, far) in near.Take(120))
                client.Send(Script2002.Chat($"{far:0} m: {actor.Name} [{(actor.IsNpc ? $"NPC, {actor.NpcRole}, {actor.NpcOrigin}" : actor.Destination is not null ? "portal" : "object")}] 0x{actor.Entity:X8}", 8));
            return true;
        }
        // @notice KIND TEXT: a chat line of the game's text type KIND (1 error, 2 combat, 4 admin, 8 standard, 128 log, 256
        // broadcast), and @float N [RESULT]: a number floated over the character (its own damage story, with the result given in
        // hex, 40000008 by default): probes of where the 2002 game can show a kill's experience (0.4.67, your "add accurate damage
        // floating numbers and experience floating numbers").
        if (words.Length >= 3 && words[0].Equals("@notice", StringComparison.OrdinalIgnoreCase) && uint.TryParse(words[1], out var textKind))
        {
            client.Send(Script2002.Chat(string.Join(' ', words[2..]), textKind));
            return true;
        }
        if (words.Length is >= 2 and <= 4 && words[0].Equals("@float", StringComparison.OrdinalIgnoreCase) && int.TryParse(words[1], out var floated))
        {
            var result = words.Length >= 3 && uint.TryParse(words[2].Replace("0x", "", StringComparison.OrdinalIgnoreCase),
                System.Globalization.NumberStyles.HexNumber, null, out var chosen) ? chosen : 0x40000008u;
            // "@float N RESULT target": over the selected creature instead, from the character (a kill's experience over its body).
            if (words.Length == 4 && words[3].Equals("target", StringComparison.OrdinalIgnoreCase) &&
                _world?.Population.Actors.TryGetValue(client.Target, out var over) == true)
                Broadcast(over, DamageStory(over.Id, over.Instance, ++over.VisualStamp, character.Id, floated, result));
            else BroadcastPlayer(client, DamageStory(character.Id, character.Instance, ++client.BehaviorStamp, character.Id, floated, result));
            Log.Info($"{character.Name}: floated {floated} with result 0x{result:X8} over {(words.Length == 4 ? $"0x{client.Target:X16}" : "itself")} (development aid).");
            return true;
        }
        // @floathook FLAGS RESULT VALUE: one story hook over the character with the StoryHookData flags given in hex (the type in the
        // low four bits; 0x100 the one it names, 0x80 the result, 0x800 its health change, 0x1000 the attacker's): a probe of which
        // hooks float a number without a combat line, for a kill's experience (0.4.67).
        if (words.Length == 4 && words[0].Equals("@floathook", StringComparison.OrdinalIgnoreCase) &&
            uint.TryParse(words[1].Replace("0x", "", StringComparison.OrdinalIgnoreCase), System.Globalization.NumberStyles.HexNumber, null, out var hookFlags) &&
            uint.TryParse(words[2].Replace("0x", "", StringComparison.OrdinalIgnoreCase), System.Globalization.NumberStyles.HexNumber, null, out var hookResult) &&
            int.TryParse(words[3], out var hookValue))
        {
            BroadcastPlayer(client, new RawMessage(0x100A8, AC2RE.Definitions.OrderingType.VISUAL_ORDERED, Script2002.Build(w =>
            {
                w.Write(character.Id); w.Write(character.Instance); w.Write(++client.BehaviorStamp);
                w.Write(2u); w.Write(character.Id);
                w.Write(1u);
                w.Write(hookFlags);
                if ((hookFlags & 0x100) != 0) w.Write(character.Id);
                if ((hookFlags & 0x20) != 0) w.Write(0UL);
                if ((hookFlags & 0x80) != 0) w.Write(hookResult);
                if ((hookFlags & 0x200) != 0) w.Write(0u);
                if ((hookFlags & 0x400) != 0) w.Write(0u);
                if ((hookFlags & 0x800) != 0) w.Write(hookValue);
                if ((hookFlags & 0x1000) != 0) w.Write(hookValue);
            })));
            Log.Info($"{character.Name}: a story hook 0x{hookFlags:X}, result 0x{hookResult:X8}, value {hookValue} (development aid).");
            return true;
        }
        // @peace: out of combat, the attack stopped (the real-game check watches a wounded creature flee without striking it again).
        if (command.Equals("@peace", StringComparison.OrdinalIgnoreCase))
        {
            client.Attacking = false; SetCombat(client, false);
            client.Send(Script2002.Chat("You stop attacking (development aid).", 8));
            return true;
        }
        // @train NAME (or "any"): a skill trained as the game's Skills window trains it; "any" is the first open one that can also be
        // raised (the real-game check raises it and compares the Skills window).
        if (words.Length >= 2 && words[0].Equals("@train", StringComparison.OrdinalIgnoreCase) && _world is not null)
        {
            var wantedSkill = command[6..].Trim();
            var skill = wantedSkill.Equals("any", StringComparison.OrdinalIgnoreCase)
                ? _world.Population.Skills.Values.Where(s => !character.Skills.ContainsKey(s.Id) && CannotTrain(character, s) is null && !s.CannotRaise && TableFor(s) is not null &&
                    !s.Name.Contains("Monster", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(s => s.Credits).ThenBy(s => s.Id).FirstOrDefault()
                : _world.Population.Skills.Values.FirstOrDefault(s => s.Name.Equals(wantedSkill, StringComparison.OrdinalIgnoreCase)) ??
                  _world.Population.Skills.Values.FirstOrDefault(s => s.Name.Contains(wantedSkill, StringComparison.OrdinalIgnoreCase));
            if (skill is null) { client.Send(Script2002.Chat($"No skill to train is named like \"{wantedSkill}\" (@trainable lists them).")); return true; }
            var (error, info) = TrainSkill(character, skill);
            if (error is not null) { client.Send(Script2002.Chat(error, 8)); return true; }
            RefreshProfession(character); _characters.Save();
            SendSkills(client); Script2002.SendExperience(client, character);
            client.Send(Script2002.Chat($"{info} (development aid)", 8));
            return true;
        }
        if (HandleWalkCommand(client, character, words)) return true;
        // @examine NAME: the lines the Examine panel shows for a person (the panel opens on the game's own click; this shows the same
        // lines in the chat, for the real-game check). Another's lines as another player sees them; yours as you see them.
        if (words.Length >= 2 && words[0].Equals("@examine", StringComparison.OrdinalIgnoreCase))
        {
            var who = command[8..].Trim();
            var person = who.Equals("me", StringComparison.OrdinalIgnoreCase) ? character : _characters.Named(who);
            if (person is null) { client.Send(Script2002.Chat($"Nobody is named {who}.")); return true; }
            var lines = PersonLines(person, person == character);
            client.Send(Script2002.Chat($"Examine {person.Name}: {string.Join(" | ", lines)}", 8));
            return true;
        }
        // @shard NAME: beside the vault shard named like NAME, outdoors or in its vault's room (the real-game check visits all 21).
        if (words.Length >= 2 && words[0].Equals("@shard", StringComparison.OrdinalIgnoreCase) && _world is not null)
        {
            var wantedShard = command[6..].Trim();
            var shard = _world.Population.Actors.Values.Where(a => IsShard(a) && a.Name.Contains(wantedShard, StringComparison.OrdinalIgnoreCase))
                .OrderBy(a => a.Name.Length).FirstOrDefault();
            if (shard is null) { client.Send(Script2002.Chat($"No shard is named like {wantedShard}.")); return true; }
            if (character.Health == 0) { client.Send(Script2002.Chat("You must be alive to travel.")); return true; }
            var beside = OutdoorGrid.IsOutdoor(shard.At.Cell)
                ? OutdoorGrid.Offset(shard.At.Cell, shard.At.X, shard.At.Y, -2f, 0) is var (sc, sx, sy) ? new Placement(sc, sx, sy, shard.At.Z, 64) : shard.At
                : _world.Population.Surfaces.NearestGround(shard.At with { X = shard.At.X - 1.5f, Heading = 64 }) is { } near && near.Cell == shard.At.Cell
                    ? near : shard.At with { Heading = 64 };
            Relocate(client, OutdoorGrid.IsOutdoor(beside.Cell) ? _world.Population.Surfaces.NearestGround(beside) ?? beside : beside);
            client.Send(Script2002.Chat($"You travel to the {shard.Name} (development aid; object 0x{shard.Id:X16}).", 8));
            Log.Info($"{character.Name} goes to the {shard.Name} (development aid; cell 0x{shard.At.Cell:X8}).");
            return true;
        }
        // @fcreate NAME: a fellowship founded as the game's Fellowship panel founds one (the real-game check's second player joins it).
        if (words.Length >= 2 && words[0].Equals("@fcreate", StringComparison.OrdinalIgnoreCase))
        {
            var fellowship = command[8..].Trim();
            if (fellowship.Length is 0 or > 32) client.Send(Script2002.Chat("Use @fcreate followed by a fellowship name of 1 to 32 characters."));
            else StartFellowship(client, fellowship, false);
            return true;
        }
        // @loot: everything this character may take from the nearest corpse in view that holds something of theirs (their own death
        // corpse, or a creature's loot that is theirs), through the game's own loot request (the real-game check's journey: loot,
        // die and recover). Put beside it first when it is further than a hand's reach.
        var glyphLoot = command.Equals("@loot glyph", StringComparison.OrdinalIgnoreCase);
        if ((glyphLoot || command.Equals("@loot", StringComparison.OrdinalIgnoreCase)) && _world is not null)
        {
            var standing = Position(character);
            var corpse = _corpseLoot.Where(p => p.Value.Owner == character.Id && p.Value.Items.Count > 0 && client.Visible.Contains(p.Key) &&
                    (!glyphLoot || p.Value.Items.Any(item => item.Entity == VaultGlyphs.GlyphEntity)))
                .Select(p => _world.Population.Actors.TryGetValue(p.Key, out var a) ? a : null).OfType<WorldActor>().Where(a => a.Health == 0)
                .OrderBy(a => WorldPopulation.Distance(standing, a.At) is var d && float.IsFinite(d) ? d : float.MaxValue).FirstOrDefault();
            if (corpse is null) { client.Send(Script2002.Chat("Nothing in view holds anything of yours to take.", 8)); return true; }
            if (WorldPopulation.Distance(standing, corpse.At) > 3.5f)
            {
                var beside = OutdoorGrid.IsOutdoor(corpse.At.Cell)
                    ? OutdoorGrid.Offset(corpse.At.Cell, corpse.At.X, corpse.At.Y, -1.5f, 0) is var (cell, x, y) ? new Placement(cell, x, y, corpse.At.Z, 64) : corpse.At
                    : corpse.At with { X = corpse.At.X - 1.2f, Heading = 64 };
                Relocate(client, _world.Population.Surfaces.NearestGround(beside) ?? beside);
                client.Send(Script2002.Chat($"You are beside {corpse.Name}; loot it again in a moment (development aid).", 8));
                return true;
            }
            if (glyphLoot)
            {
                if (client.OpenLoot != corpse.Id)
                {
                    OpenCorpse(client, corpse);
                    Log.Info($"{character.Name} opened the glyph corpse {corpse.Name} (development aid).");
                }
                else
                {
                    var glyph = _corpseLoot[corpse.Id].Items.First(item => item.Entity == VaultGlyphs.GlyphEntity);
                    UseCorpseItem(client, glyph.Id, character.Id);
                }
                return true;
            }
            var held = _corpseLoot[corpse.Id].Items.Count;
            HandleLootRequest(client, new LootRequest(0x820E0036, corpse.Id, character.Id, null));
            Log.Info($"{character.Name} looted {corpse.Name}: {held - (_corpseLoot.TryGetValue(corpse.Id, out var rest) ? rest.Items.Count : 0)} of {held} item(s) taken (development aid).");
            return true;
        }
        // @ready: every skill recharged at once (the real-game check recalls three times in a row).
        if (command.Equals("@ready", StringComparison.OrdinalIgnoreCase))
        {
            var recharging = character.SkillCooldowns.Keys.ToList();
            character.SkillCooldowns.Clear();
            foreach (var skillId in recharging) SendSkillInfo(client, skillId);
            client.Send(Script2002.Chat($"{recharging.Count} skill(s) recharged (development aid).", 8));
            return true;
        }
        // @level N: experience up to level N's start, as kills would give it (the real-game check fights at levels 1, 10 and 30).
        if (words.Length == 2 && words[0].Equals("@level", StringComparison.OrdinalIgnoreCase))
        {
            if (!uint.TryParse(words[1], out var wantedLevel) || wantedLevel == 0)
            { client.Send(Script2002.Chat("Use @level followed by a level, e.g. @level 10.")); return true; }
            var goal = PlayerProgression.ForNumber(wantedLevel);
            if (character.Experience >= goal.Experience)
            { client.Send(Script2002.Chat($"You are level {character.Level} already (development aid).", 8)); return true; }
            var given = AwardExperience(client, character, (uint)Math.Min(uint.MaxValue, goal.Experience - character.Experience), rated: false);
            client.Send(Script2002.Chat($"You are given {given} experience: level {character.Level} (development aid).", 8));
            Log.Info($"{character.Name} is level {character.Level} (development aid).");
            return true;
        }
        // @creatures [METRES]: the living creatures within METRES (80), by name, with how many and their levels (a camp against the
        // country round it; the real-game check's tour writes them down).
        if (words.Length is 1 or 2 && words[0].Equals("@creatures", StringComparison.OrdinalIgnoreCase) && _world is not null)
        {
            var radius = words.Length == 2 && float.TryParse(words[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var cr) ? Math.Clamp(cr, 5, 2000) : 80f;
            var standing = Position(character);
            var alive = _world.Population.Actors.Values.Where(a => a.IsCreature && a.Health > 0 && WorldPopulation.Distance(standing, a.At) <= radius).ToList();
            var kinds = alive.GroupBy(a => a.Name).OrderBy(g => g.Min(a => a.Level)).ThenBy(g => g.Key)
                .Select(g => (Name: g.Key, Count: g.Count(), Low: g.Min(a => a.Level), High: g.Max(a => a.Level))).ToList();
            static string Levels(uint low, uint high) => high > low ? $"level {low}-{high}" : $"level {low}";
            client.Send(Script2002.Chat($"{alive.Count} creature(s) within {radius:0} m (development aid){(alive.Count == 0 ? "." : ":")}", 8));
            foreach (var kind in kinds.Take(40)) client.Send(Script2002.Chat($"{kind.Name}: {kind.Count}, {Levels(kind.Low, kind.High)}", 8));
            Log.Info($"Creatures near {character.Name} (cell 0x{standing.Cell:X8}, {radius:0} m): " +
                     $"{(kinds.Count == 0 ? "none" : string.Join("; ", kinds.Select(k => $"{k.Name} x{k.Count} {Levels(k.Low, k.High)}")))}.");
            return true;
        }
        // @celebrate: a level's effect, minute of sparkles and victory cheer without the level (CelebrationGameplay.cs).
        // "@celebrate end" takes the sparkles away at once.
        if (command.Equals("@celebrate", StringComparison.OrdinalIgnoreCase))
        {
            Celebrate(client);
            client.Send(Script2002.Chat($"Celebrating: the level-up sparkles for {CelebrationSeconds:0} seconds and the victory cheer (development aid).", 8));
            return true;
        }
        if (command.Equals("@celebrate end", StringComparison.OrdinalIgnoreCase))
        {
            EndCelebration(client);
            client.Send(Script2002.Chat("The celebration's sparkles are gone (development aid).", 8));
            return true;
        }
        // @tradeoffer 47000FD8: the first such thing in the pack offered in the open trade window, as dragging it there does;
        // @tradeaccept: the window's Accept pressed (TradeGameplay.cs; the real-game check cannot click the game's own buttons).
        if (words.Length == 2 && words[0].Equals("@tradeoffer", StringComparison.OrdinalIgnoreCase) &&
            uint.TryParse(words[1].Replace("0x", "", StringComparison.OrdinalIgnoreCase), System.Globalization.NumberStyles.HexNumber, null, out var offerEntity))
        {
            if (character.Items.FirstOrDefault(i => i.Equipped == 0 && i.Entity == offerEntity) is not { } offered)
            { client.Send(Script2002.Chat($"Nothing of 0x{offerEntity:X8} is in your pack (development aid).")); return true; }
            OfferTradeItem(client, offered.Quantity, offered.Id);
            return true;
        }
        if (command.Equals("@tradeaccept", StringComparison.OrdinalIgnoreCase)) { AcceptTrade(client); return true; }
        // @playfx 8100007A: one of the character's own effects played on it (a sound, a glimmer), to choose sounds by ear;
        // @shopsound BUY SELL: the effects a sale plays on the vendor (ShopWindowGameplay.ShopSounds), until the world restarts.
        if (words.Length == 2 && words[0].Equals("@playfx", StringComparison.OrdinalIgnoreCase) &&
            uint.TryParse(words[1].Replace("0x", "", StringComparison.OrdinalIgnoreCase), System.Globalization.NumberStyles.HexNumber, null, out var playFx))
        {
            BroadcastPlayer(client, DoFx(character.Id, character.Instance, ++client.BehaviorStamp, playFx));
            client.Send(Script2002.Chat($"Effect 0x{playFx:X8} played on you (development aid).", 8));
            return true;
        }
        if (words.Length == 3 && words[0].Equals("@shopsound", StringComparison.OrdinalIgnoreCase) &&
            uint.TryParse(words[1].Replace("0x", "", StringComparison.OrdinalIgnoreCase), System.Globalization.NumberStyles.HexNumber, null, out var buySound) &&
            uint.TryParse(words[2].Replace("0x", "", StringComparison.OrdinalIgnoreCase), System.Globalization.NumberStyles.HexNumber, null, out var sellSound))
        {
            ShopSounds[0] = buySound; ShopSounds[1] = sellSound;
            client.Send(Script2002.Chat($"Sales now play 0x{buySound:X8} (buying) and 0x{sellSound:X8} (selling) on the vendor, until the world restarts (development aid).", 8));
            return true;
        }
        // @hurt N: lose N health (not below 1), to try a heal.
        // @calm: every creature fighting the character lets it go, and none starts a fight with it for 30 seconds (for tests that
        // need the character out of combat: since 0.4.51 creatures go round what stands in their way, so a passer-by joins more often).
        // "@calm SECONDS": for that long instead (@calm 0: let go, and fights may start again at once).
        if (command.Equals("@calm", StringComparison.OrdinalIgnoreCase) ||
            words.Length == 2 && words[0].Equals("@calm", StringComparison.OrdinalIgnoreCase) && uint.TryParse(words[1], out _))
        {
            var seconds = words.Length == 2 ? Math.Min(600, uint.Parse(words[1])) : 30u;
            client.ProtectedUntil = words.Length == 2 ? Elapsed + seconds : Math.Max(client.ProtectedUntil, Elapsed + seconds);
            var released = 0;
            foreach (var pursuer in _world!.Population.Actors.Values.Where(a => a.IsCreature && a.Attacker == character.Id))
            { pursuer.Attacker = 0; pursuer.NextAggroCheck = client.ProtectedUntil; released++; }
            client.Send(Script2002.Chat($"Calm: {released} creature(s) let you go, and none starts a fight with you for {seconds} seconds (development aid).", 8));
            return true;
        }
        // @unwield main|off|head: what that hand (or the head, 0.4.92: the cloth hat's check) holds goes back to the pack, through the very unequip the game's own request makes.
        if (words.Length == 2 && words[0].Equals("@unwield", StringComparison.OrdinalIgnoreCase) && words[1].ToLowerInvariant() is "main" or "off" or "head")
        {
            var hand = words[1].Equals("off", StringComparison.OrdinalIgnoreCase) ? 0x80u : words[1].Equals("head", StringComparison.OrdinalIgnoreCase) ? 0x1u : 0x40u;
            if (character.Items.FirstOrDefault(i => i.Equipped == hand) is not { } held)
            { client.Send(Script2002.Chat($"Your {(hand == 0x80 ? "off hand" : hand == 0x1 ? "head" : "main hand")} holds nothing.")); return true; }
            ChangeEquipment(client, new EquipmentRequest(false, character.Id, held.Id, hand, (uint)character.Items.Count(i => i.Equipped == 0)));
            return true;
        }
        // @weaken PERCENT: the selected creature drops to PERCENT of its health (at least 1), to see it flee (CreatureAggression).
        if (words.Length == 2 && words[0].Equals("@weaken", StringComparison.OrdinalIgnoreCase))
        {
            if (!uint.TryParse(words[1], out var percent) || percent is 0 or > 100 || _world is null ||
                !_world.Population.Actors.TryGetValue(client.Target, out var weakened) || !weakened.IsCreature || weakened.Health == 0)
            { client.Send(Script2002.Chat("Select a living creature, then use @weaken followed by a percentage, e.g. @weaken 10.")); return true; }
            // Whole points, at least 1 (0.4.60: health and blows are whole numbers).
            weakened.Health = Math.Max(1, (uint)(weakened.Maximum * (ulong)percent / 100));
            // A creature at home and unprovoked recovers on the next tick; held off for a minute so the weakening can be fought.
            weakened.RecoverAt = Elapsed + 60;
            SendCreatureHealth(weakened);
            client.Send(Script2002.Chat($"{weakened.Name} is weakened to {weakened.Health} of {weakened.Maximum} health for a minute (development aid).", 8));
            return true;
        }
        if (words.Length == 2 && words[0].Equals("@hurt", StringComparison.OrdinalIgnoreCase))
        {
            if (!uint.TryParse(words[1], out var amount) || amount == 0 || character.Health == 0)
            { client.Send(Script2002.Chat("Use @hurt followed by a whole number, e.g. @hurt 60, while alive.")); return true; }
            character.Health = Math.Max(1, character.Health - Math.Min(character.Health, amount));
            Script2002.SendVitals(client, character);
            client.Send(Script2002.Chat($"You lose health: {character.Health} left (development aid).", 8));
            return true;
        }
        // Test aids (--dev, build 201): @vigor N sets one's vigor (up to the cap), @stun N stuns oneself for N seconds, so a skill's
        // low-vigor and stun refusals can be checked.
        if (words.Length == 2 && words[0].Equals("@vigor", StringComparison.OrdinalIgnoreCase))
        {
            if (!uint.TryParse(words[1], out var amount) || character.Health == 0)
            { client.Send(Script2002.Chat("Use @vigor followed by a whole number, e.g. @vigor 0, while alive.")); return true; }
            character.Vigor = Math.Min(amount, character.VigorCap);
            Script2002.SendVitals(client, character);
            client.Send(Script2002.Chat($"Your vigor is {character.Vigor} (development aid).", 8));
            return true;
        }
        if (words.Length == 2 && words[0].Equals("@stun", StringComparison.OrdinalIgnoreCase))
        {
            if (!float.TryParse(words[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds) ||
                seconds is <= 0 or > 30 || character.Health == 0)
            { client.Send(Script2002.Chat("Use @stun followed by seconds from 1 to 30, e.g. @stun 3, while alive.")); return true; }
            client.StunnedUntil = Elapsed + seconds;
            client.Send(Script2002.Chat($"You are stunned for {seconds:0.#} seconds (development aid).", 8));
            return true;
        }
        // Test aid (--dev, build 201): @quickslot N SKILL puts a skill (its name or number) on slot N of the bar, as dragging it
        // there does, so the real-game check can watch a skill's recharge ring (Lifestone Recall's, say) on the bar.
        if (words.Length >= 3 && words[0].Equals("@quickslot", StringComparison.OrdinalIgnoreCase) && _world is not null)
        {
            var wanted = string.Join(' ', words[2..]);
            var found = uint.TryParse(wanted.Replace("0x", "", StringComparison.OrdinalIgnoreCase), System.Globalization.NumberStyles.HexNumber, null, out var number) &&
                        _world.Population.Skills.ContainsKey(number) ? number
                : _world.Population.Skills.Values.Where(k => k.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)).Select(k => k.Id).FirstOrDefault();
            if (!uint.TryParse(words[1], out var slotNumber) || slotNumber is < 1 || slotNumber > Script2002.HotbarSlots || found == 0)
            { client.Send(Script2002.Chat($"Use @quickslot followed by a slot from 1 to {Script2002.HotbarSlots} and a skill's name or number, e.g. @quickslot 6 Lifestone Recall.")); return true; }
            OwnBar(character);
            character.Hotbar[slotNumber - 1] = new SavedShortcut { Kind = SavedShortcut.Skill, Value = found };
            _characters.Save();
            client.Send(Script2002.Initialize(character));
            client.Send(Script2002.Chat($"{SkillName(found)} is on quickslot {slotNumber} (development aid).", 8));
            return true;
        }
        // @goto NAME: next to the nearest NPC whose name contains NAME (a vendor, a hunt giver; @npcs NAME says where they are).
        if (words.Length >= 2 && words[0].Equals("@goto", StringComparison.OrdinalIgnoreCase))
        {
            var wanted = command[5..].Trim();
            if (_world is null || character.Health == 0) { client.Send(Script2002.Chat("You must be alive to travel.")); return true; }
            if (TeleportToKingdomStone(client, character, wanted)) return true; // "@goto kingdom Dominion 3": a kingdom's stone (KingdomGameplay.cs)
            if (TeleportToCraftingHall(client, character, wanted)) return true; // "@goto hall": Arwic's Crafting Hall (CraftingVocations.cs)
            var from = Position(character);
            // "@goto shop": the nearest NPC that sells something (some NPCs of the game's data are named "Vendor 20" and sell nothing).
            var shop = wanted.Equals("shop", StringComparison.OrdinalIgnoreCase);
            // "@goto chest": the nearest treasure chest (TreasureChestGameplay.cs), by straight distance (a dungeon's own coordinates).
            var chestWanted = wanted.Equals("chest", StringComparison.OrdinalIgnoreCase);
            // "@goto cache": the nearest adventurer's cache (ArmouryGameplay.cs, 0.4.77).
            var cacheWanted = wanted.Equals("cache", StringComparison.OrdinalIgnoreCase);
            // "@goto 0x47000872": the nearest placement of that identity (a restored quest's obelisk of one region, 0.4.75).
            var identity = wanted.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && uint.TryParse(wanted[2..], System.Globalization.NumberStyles.HexNumber, null, out var source) ? source : 0;
            var npc = _world.Population.Actors.Values.Where(a => cacheWanted ? _caches.Contains(a.Id) : chestWanted ? IsChest(a.Id) : identity != 0 ? a.IsNpc && WorldPopulation.NpcIdentity(a) == identity
                    : a.IsNpc && (shop ? a.StoreOffers.Count > 0 : a.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(a => a.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(a => WorldPopulation.Distance(from, a.At) is var d && float.IsFinite(d) ? d : float.MaxValue).FirstOrDefault();
            if (npc is null)
            {
                if (GoToZone(client, wanted)) return true; // a conflict zone (PvpGameplay.cs)
                // A town of events.json: its arrival point (where its people and, beside the Lugian halls, the portal hall are).
                if (Events.Towns.FirstOrDefault(t => t.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase)) is { } town)
                {
                    var townArrival = new Placement(town.Cell, town.X, town.Y, town.Z, 0);
                    Relocate(client, _world.Population.Surfaces.NearestGround(townArrival) ?? townArrival);
                    client.Send(Script2002.Chat($"You travel to {town.Name} (development aid).", 8));
                    return true;
                }
                client.Send(Script2002.Chat($"No NPC matches \"{wanted}\".")); return true;
            }
            var beside = OutdoorGrid.IsOutdoor(npc.At.Cell)
                ? OutdoorGrid.Offset(npc.At.Cell, npc.At.X, npc.At.Y, -2, 0) is var (cell, x, y) ? new Placement(cell, x, y, npc.At.Z, 64) : npc.At
                : npc.At with { X = npc.At.X - 1.5f, Heading = 64 };
            Relocate(client, beside);
            client.Send(Script2002.Chat($"You travel to {npc.Name} (development aid; object 0x{npc.Id:X16}).", 8));
            return true;
        }
        // @gold N: N gold in the pouch, as kills would give it (for trying the vendors).
        if (words.Length == 2 && words[0].Equals("@gold", StringComparison.OrdinalIgnoreCase))
        {
            if (!uint.TryParse(words[1], out var gold) || gold == 0 || character.Gold > uint.MaxValue - gold)
                client.Send(Script2002.Chat("Use @gold followed by a whole number, e.g. @gold 100."));
            else
            {
                character.Gold += gold;
                _characters.Save();
                Script2002.SendVitals(client, character); // the gold as a stat update (the whole world-entry message is not needed for it)
                client.Send(Script2002.Chat($"You are given {gold} gold (development aid). You have {character.Gold}.", 8));
            }
            return true;
        }
        // @crit always|never|normal: force critical hits on or off for everyone, so a test can see one (the rule is 5%).
        if (words.Length == 2 && words[0].Equals("@crit", StringComparison.OrdinalIgnoreCase))
        {
            _forcedCritical = words[1].ToLowerInvariant() switch { "always" => true, "never" => false, _ => null };
            client.Send(Script2002.Chat($"Critical hits: {words[1].ToLowerInvariant() switch { "always" => "always", "never" => "never", _ => "by chance" }} (development aid).", 8));
            return true;
        }
        // @defence always|never|chance: every block, parry and counter succeeds, none does, or by chance (CombatDefence.cs).
        if (words.Length == 2 && words[0].Equals("@defence", StringComparison.OrdinalIgnoreCase))
        {
            _forcedDefence = words[1].ToLowerInvariant() switch { "always" => true, "never" => false, _ => null };
            client.Send(Script2002.Chat($"Blocks, parries and counters: {words[1].ToLowerInvariant() switch { "always" => "always", "never" => "never", _ => "by chance" }} (development aid).", 8));
            return true;
        }
        // @treasure always|off: every kill drops treasure (or by chance again); @treasure LEVEL [GRADE]: one treasure, rolled
        // as for a creature of that level (or in that grade), straight into the pack. Development aids for the treasure tests.
        if (words.Length >= 2 && words[0].Equals("@treasure", StringComparison.OrdinalIgnoreCase))
        {
            if (words[1].Equals("always", StringComparison.OrdinalIgnoreCase) || words[1].Equals("off", StringComparison.OrdinalIgnoreCase))
            {
                _treasureAlways = words[1].Equals("always", StringComparison.OrdinalIgnoreCase);
                _treasureGrade = _treasureAlways && words.Length >= 3 && int.TryParse(words[2], out var fixedGrade) ? Math.Clamp(fixedGrade, 0, TreasureCatalog.MaximumGrade) : -1;
                client.Send(Script2002.Chat($"Treasure: {(_treasureAlways ? "every kill" : "by chance")} (development aid).", 8));
                return true;
            }
            if (!uint.TryParse(words[1], out var level) || level is 0 or > 200) { client.Send(Script2002.Chat("@treasure LEVEL [GRADE], or @treasure always|off.")); return true; }
            if (character.Items.Count(i => i.Equipped == 0) >= Backpack.Capacity) { client.Send(Script2002.Chat("Your backpack is full.")); return true; }
            var forced = words.Length >= 3 && int.TryParse(words[2], out var g) ? Math.Clamp(g, 0, TreasureCatalog.MaximumGrade) : -1;
            if (_world!.Population.Treasure.Roll(level, character, 0, Random.Shared) is not { } rolled)
            { client.Send(Script2002.Chat("No treasure suits that level.")); return true; }
            var grade = forced >= 0 ? forced : rolled.Grade;
            var given = new SavedItem { Id = NextCharacterItemId(character), Entity = rolled.Item.Entity, Visual = rolled.Item.Visual,
                Implement = rolled.Item.Implement, Mask = rolled.Item.Mask, Hand = rolled.Item.Hand,
                Name = TreasureCatalog.GradedName(rolled.Item.Name, grade), LootGrade = grade };
            given.TakeDefinitionFrom(rolled.Item);
            AttachTreasureProperty(given, grade);
            character.Items.Add(given);
            _characters.Save();
            client.Send(Script2002.Item(character, given));
            RefreshPack(client, character);
            client.Send(Script2002.Chat($"You are given {given.Name} (treasure grade {grade}, entity 0x{given.Entity:X8}; development aid).", 8));
            return true;
        }
        // @use NAME: the nearest world object in view whose name holds NAME (a portal, a lifestone, a person), used as a double-click
        // uses it; beyond its reach the character is first put beside it, to use it again a moment later. @attack NAME and
        // @target NAME: the nearest living creature in view so named, targeted (its glow lit) and, for @attack, fought with the
        // auto-attack. The real-game check takes portals and fights with them (0.4.67).
        if (words.Length >= 2 && words[0].ToLowerInvariant() is "@use" or "@attack" or "@target" && _world is not null)
        {
            var verb = words[0].ToLowerInvariant();
            var wanted = command[verb.Length..].Trim();
            var from = Position(character);
            var found = _world.Population.Actors.Values
                .Where(a => client.Visible.Contains(a.Id) && (verb == "@use" && wanted.Equals("portal", StringComparison.OrdinalIgnoreCase) ? a.IsPortal
                    : a.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase)) && (verb == "@use" || a.IsCreature && a.Health > 0))
                .OrderBy(a => WorldPopulation.Distance(from, a.At) is var d && float.IsFinite(d) ? d : float.MaxValue).FirstOrDefault();
            if (found is null) { client.Send(Script2002.Chat($"Nothing named \"{wanted}\" is in view.")); return true; }
            var reach = verb == "@use" ? (found.IsNpc ? 8f : IsShard(found) ? ShardReach : 4f) : 3.5f;
            if (WorldPopulation.Distance(from, found.At) > reach - 0.5f)
            {
                var beside = OutdoorGrid.IsOutdoor(found.At.Cell)
                    ? OutdoorGrid.Offset(found.At.Cell, found.At.X, found.At.Y, -1.5f, 0) is var (cell, x, y) ? new Placement(cell, x, y, found.At.Z, 64) : found.At
                    : found.At with { X = found.At.X - 1.2f, Heading = 64 };
                Relocate(client, _world.Population.Surfaces.NearestGround(beside) ?? beside);
                client.Send(Script2002.Chat($"You are beside {found.Name}; {verb[1..]} it again in a moment (development aid).", 8));
                if (verb == "@use") return true;
                client.WorldUseReadyAt = 0;
            }
            if (verb == "@use") { client.WorldUseReadyAt = 0; UseWorldObject(client, found.Id); return true; }
            Select(client, found.Id);
            if (verb == "@attack") { SetCombat(client, true); client.NextAttack = Elapsed; }
            client.Send(Script2002.Chat($"You {(verb == "@attack" ? "attack" : "target")} {found.Name} (development aid; object 0x{found.Id:X16}).", 8));
            Log.Info($"{character.Name} {(verb == "@attack" ? "attacks" : "targets")} {found.Name} (development aid; 0x{found.Id:X16}).");
            return true;
        }
        // @wield 47000FFA [main|off]: an installed item definition in a hand, through the very equip the game's own request makes
        // (the one in the pack, else a new copy put there first): the real-game check holds a sword and a shield with it (0.4.66).
        if (words.Length is 2 or 3 && words[0].Equals("@wield", StringComparison.OrdinalIgnoreCase))
        {
            // A word in place of the number (0.4.67, the real-game check's tour): the hand-held definition named like it, for
            // the hand asked for (@wield bow, @wield staff, @wield dagger off).
            var offHand = words.Length == 3 && words[2].Equals("off", StringComparison.OrdinalIgnoreCase);
            if (_world is null || ItemDefinition(words[1], offHand ? 0x80u : 0xC0u, character) is not { } wanted ||
                !_world.Population.ItemTemplates.TryGetValue(wanted, out var held) || (held.Mask & 0xC0) == 0 ||
                words.Length == 3 && words[2].ToLowerInvariant() is not ("main" or "off"))
            { client.Send(Script2002.Chat("Use @wield followed by a hand-held item definition (or a word of its name) and main or off, e.g. @wield 47000FFA off, @wield bow.")); return true; }
            var slot = words.Length == 3 ? (words[2].Equals("off", StringComparison.OrdinalIgnoreCase) ? 0x80u : 0x40u) : (held.Mask & 0x40) != 0 ? 0x40u : 0x80u;
            // A starting weapon (1 to 2 at every level) only when it is the one carried: a test fights with one that grows (0.4.69).
            var carried = character.Items.Where(i => i.Equipped == 0 && i.Entity == held.Entity && (!held.Authored || i.Name == held.Name)).OrderBy(i => Weapons.Fixed(i)).FirstOrDefault();
            if (carried is null)
            {
                if (character.Items.Count(candidate => candidate.Equipped == 0) >= Backpack.Capacity) { client.Send(Script2002.Chat("Your backpack is full.")); return true; }
                carried = CopyOf(held, NextCharacterItemId(character));
                character.Items.Add(carried);
                _characters.Save();
                client.Send(Script2002.Item(character, carried));
                RefreshPack(client, character);
            }
            var bagIndex = (uint)character.Items.Where(candidate => candidate.Equipped == 0).ToList().IndexOf(carried);
            ChangeEquipment(client, new EquipmentRequest(true, character.Id, carried.Id, slot, bagIndex));
            return true;
        }
        // @fill [N] [ITEM]: the backpack brought to N items (Backpack.Capacity, 250, when no number is given): copies of one item
        // definition (Leather Boots, 47000FDC, when none is named) put in, or taken out again when it holds more (those copies only,
        // never anything attuned, authored, crafted, graded or of a quest). The backpack's size tested in the real game (0.4.69).
        if (words.Length is >= 1 and <= 3 && words[0].Equals("@fill", StringComparison.OrdinalIgnoreCase))
        {
            var goal = Backpack.Capacity;
            if (words.Length >= 2 && (!int.TryParse(words[1], out goal) || goal < 0 || goal > Backpack.Capacity))
            { client.Send(Script2002.Chat($"Use @fill, or @fill followed by 0 to {Backpack.Capacity} items and an item definition.")); return true; }
            if (_world is null || (words.Length == 3 ? ItemDefinition(words[2], 0) : 0x47000FDCu) is not { } filler ||
                !_world.Population.ItemTemplates.TryGetValue(filler, out var fillerTemplate))
            { client.Send(Script2002.Chat("Use @fill N followed by an installed item definition, e.g. @fill 250 47000FDC.")); return true; }
            var pack = character.Items.Where(i => i.Equipped == 0).ToList();
            var added = 0; var removed = 0;
            for (var count = pack.Count; count < goal; count++, added++)
            {
                var copy = CopyOf(fillerTemplate, NextCharacterItemId(character));
                character.Items.Add(copy);
                client.Send(Script2002.Item(character, copy));
            }
            foreach (var copy in pack.Where(i => i.Entity == filler && !i.Authored && !i.Bonded && i.Quest == 0 && i.CraftedRecipe == 0 && i.LootGrade == 0)
                                     .Reverse().Take(Math.Max(0, pack.Count - goal)).ToList())
            {
                character.Items.Remove(copy);
                client.Send(Script2002.ItemRemoved(copy.Id));
                client.Send(DestroyObject(copy.Id, copy.InstanceFor(character)));
                removed++;
            }
            _characters.Save();
            RefreshPack(client, character);
            var holds = character.Items.Count(i => i.Equipped == 0);
            client.Send(Script2002.Chat($"Your backpack holds {holds} of {Backpack.Capacity} items ({added} {fillerTemplate.Name} put in, {removed} taken out; development aid).", 8));
            Log.Info($"{character.Name}'s backpack holds {holds} of {Backpack.Capacity} items ({added} put in, {removed} taken out; development aid).");
            return true;
        }
        // @wear 47000FD5: a piece of clothing or armour on the body, through the very equip the game's own request makes (the one in
        // the pack, else a new copy put there first), to its own slot: the real-game check's armour pictures (0.4.74).
        if (words.Length == 2 && words[0].Equals("@wear", StringComparison.OrdinalIgnoreCase))
        {
            if (_world is null || ItemDefinition(words[1], 0) is not { } wornEntity || !_world.Population.ItemTemplates.TryGetValue(wornEntity, out var piece) ||
                (piece.Mask & Apparel.AllSlots & ~Apparel.HandSlots) == 0)
            { client.Send(Script2002.Chat("Use @wear followed by a piece of clothing or armour's item definition, e.g. @wear 47000FD5.")); return true; }
            var bodySlot = Enumerable.Range(0, 11).Select(b => 1u << b).First(s => (piece.Mask & s) != 0 && !Apparel.IsHand(s));
            var carriedPiece = character.Items.FirstOrDefault(i => i.Equipped == 0 && i.Entity == piece.Entity && (!piece.Authored || i.Name == piece.Name));
            if (carriedPiece is null)
            {
                if (character.Items.Count(candidate => candidate.Equipped == 0) >= Backpack.Capacity) { client.Send(Script2002.Chat("Your backpack is full.")); return true; }
                carriedPiece = CopyOf(piece, NextCharacterItemId(character));
                character.Items.Add(carriedPiece);
                _characters.Save();
                client.Send(Script2002.Item(character, carriedPiece));
                RefreshPack(client, character);
            }
            var wornIndex = (uint)character.Items.Where(candidate => candidate.Equipped == 0).ToList().IndexOf(carriedPiece);
            ChangeEquipment(client, new EquipmentRequest(true, character.Id, carriedPiece.Id, bodySlot, wornIndex));
            return true;
        }
        // @shoptake N: the shop window's Nth item taken, as dragging it to the pack does (the real-game check, 0.4.74).
        if (words.Length == 2 && words[0].Equals("@shoptake", StringComparison.OrdinalIgnoreCase))
        {
            var wares = ShopWares(client); // the Nth ware, the window's titles not counted
            if (client.ShopWindowVendor == 0 || !int.TryParse(words[1], out var shownAt) || shownAt < 1 || shownAt > wares.Count)
            { client.Send(Script2002.Chat("Open a vendor's window first (double-click them), then @shoptake N.")); return true; }
            var shownId = wares[shownAt - 1];
            var windowAt = (uint)client.ShopItems.Keys.ToList().IndexOf(shownId);
            var packAt = (uint)character.Items.Count(i => i.Equipped == 0);
            HandleShopWindowRequest(client, new LootRequest(0x820E0036, client.ShopWindowVendor, character.Id, shownId) {
                SourceSlot = windowAt, TargetSlot = packAt,
                MoveData = Script2002.CorpsePickup(character.Id, client.ShopWindowVendor, shownId, windowAt, packAt, client.LegionsClient) });
            return true;
        }
        // @benchtake N: the crafting bench window's Nth recipe taken, as dragging it to the pack does (the real-game check, 0.4.91).
        if (words.Length == 2 && words[0].Equals("@benchtake", StringComparison.OrdinalIgnoreCase))
        {
            var recipes = BenchRecipeItems(client); // the Nth recipe, the window's tabs not counted
            if (client.BenchForge == 0 || !int.TryParse(words[1], out var shownRecipe) || shownRecipe < 1 || shownRecipe > recipes.Count)
            { client.Send(Script2002.Chat("Open a forge's bench first (double-click it, or @bench), then @benchtake N.")); return true; }
            var recipeItem = recipes[shownRecipe - 1];
            var recipeAt = (uint)client.BenchItems.Keys.ToList().IndexOf(recipeItem);
            var recipePackAt = (uint)character.Items.Count(i => i.Equipped == 0);
            HandleBenchWindowRequest(client, new LootRequest(0x820E0036, client.BenchForge, character.Id, recipeItem) {
                SourceSlot = recipeAt, TargetSlot = recipePackAt,
                MoveData = Script2002.CorpsePickup(character.Id, client.BenchForge, recipeItem, recipeAt, recipePackAt, client.LegionsClient) });
            return true;
        }
        // @benchtab N: the bench window's Nth tab (1 to 6), double-clicked.
        if (words.Length == 2 && words[0].Equals("@benchtab", StringComparison.OrdinalIgnoreCase))
        {
            var tabs = client.BenchItems.Where(p => p.Value.Code < 0).Select(p => p.Key).ToList();
            if (client.BenchForge == 0 || !int.TryParse(words[1], out var tabAt) || tabAt < 1 || tabAt > tabs.Count)
            { client.Send(Script2002.Chat("Open a forge's bench first (double-click it, or @bench), then @benchtab N (1 to 6).")); return true; }
            UseBenchItem(client, tabs[tabAt - 1], 0);
            return true;
        }
        // @item 47000FDC: a copy of an installed item definition in the pack (clothing, armour, the loot catalogue), for
        // testing what the game does with it. The item is made exactly as loot is.
        // @item WORD main|off: the definition @wield WORD main|off would hold, put in the pack first (the game takes the item in
        // before it is equipped).
        if (words.Length is 2 or 3 && words[0].Equals("@item", StringComparison.OrdinalIgnoreCase) &&
            (words.Length == 2 || words[2].ToLowerInvariant() is "main" or "off"))
        {
            var hands = words.Length == 3 ? (words[2].Equals("off", StringComparison.OrdinalIgnoreCase) ? 0x80u : 0xC0u) : 0u;
            if (_world is null || ItemDefinition(words[1], hands) is not { } entity ||
                !_world.Population.ItemTemplates.TryGetValue(entity, out var template))
            { client.Send(Script2002.Chat("Use @item followed by an installed item definition, e.g. @item 47000FDC.")); return true; }
            if (character.Items.Count(candidate => candidate.Equipped == 0) >= Backpack.Capacity)
            { client.Send(Script2002.Chat("Your backpack is full.")); return true; }
            var item = CopyOf(template, NextCharacterItemId(character));
            character.Items.Add(item);
            _characters.Save();
            client.Send(Script2002.Item(character, item));
            RefreshPack(client, character);
            client.Send(Script2002.Chat($"{item.Name} is put in your backpack (development aid).", 8));
            return true;
        }
        // @raid [N]: a raid on the town nearest the character now (N raiders, else the content file's number); @boss: a roaming
        // boss grown from the creature nearest the character; @event end: ends both, as their time running out would.
        if (words.Length is 1 or 2 && words[0].Equals("@raid", StringComparison.OrdinalIgnoreCase))
        {
            var count = Events.Raids?.Raiders ?? 5;
            if (words.Length == 2 && (!int.TryParse(words[1], out count) || count is < 1 or > 20))
            { client.Send(Script2002.Chat("Use @raid, or @raid followed by 1 to 20 raiders.")); return true; }
            if (StartRaid(Position(character), count) is { } why) client.Send(Script2002.Chat(why));
            return true;
        }
        if (command.Equals("@boss", StringComparison.OrdinalIgnoreCase))
        {
            if (StartBoss(Position(character)) is { } why) client.Send(Script2002.Chat(why));
            return true;
        }
        if (words[0].Equals("@incursion", StringComparison.OrdinalIgnoreCase))
        {
            if (StartIncursion(Position(character), command.Length > 10 ? command[10..].Trim() : "") is { } why) client.Send(Script2002.Chat(why));
            return true;
        }
        if (command.Equals("@event end", StringComparison.OrdinalIgnoreCase))
        {
            if (_raid is null && _boss is null && _incursion is null) client.Send(Script2002.Chat("No world event is under way."));
            EndRaid(); EndBoss(); EndIncursion(false);
            return true;
        }
        // @die: dies on the spot, through the same death sequence a creature's blow uses (vitae included).
        if (command.Equals("@die", StringComparison.OrdinalIgnoreCase))
        {
            if (character.Health == 0) client.Send(Script2002.Chat("You are already dead."));
            else KillPlayer(client, character, "a development aid");
            return true;
        }
        // "@hunt kin": a creature the captures never saw drop anything, which drops from its kin's table (Kingsland's rule).
        var kinOnly = command.Equals("@hunt kin", StringComparison.OrdinalIgnoreCase);
        var glyphOnly = command.Equals("@hunt glyph", StringComparison.OrdinalIgnoreCase);
        // "@hunt NAME": the nearest living creature whose name contains NAME, in a dungeon too (a quest's creatures, a warden).
        var named = !kinOnly && !glyphOnly && command.StartsWith("@hunt ", StringComparison.OrdinalIgnoreCase) ? command[6..].Trim() : "";
        var hunt = kinOnly || glyphOnly || named.Length > 0 || command.Equals("@hunt", StringComparison.OrdinalIgnoreCase);
        var start = command.Equals("@start", StringComparison.OrdinalIgnoreCase);
        if (!hunt && !start) return false;

        if (character.Health == 0) { client.Send(Script2002.Chat("You must be alive to travel.")); return true; }
        if (_world is null) return true;

        if (start)
        {
            Relocate(client, Appearance.Find(character.Species, character.Sex)!.Start);
            client.Send(Script2002.Chat("You return to your starting place.", 8));
            return true;
        }

        var here = Position(character);
        var population = _world.Population;
        if (named.Length > 0 || glyphOnly)
        {
            // "@hunt level N": the nearest living creature of level N outdoors (the real-game check's fights at levels 1, 10, 30).
            var byLevel = named.StartsWith("level ", StringComparison.OrdinalIgnoreCase) && uint.TryParse(named[6..].Trim(), out var huntedLevel) ? huntedLevel : 0;
            // "@hunt dungeon NAME": a living creature in the rooms of the dungeon named like NAME (the Arwic Mines: @hunt dungeon Mines).
            var dungeon = named.StartsWith("dungeon ", StringComparison.OrdinalIgnoreCase)
                ? population.DungeonList.FirstOrDefault(d => d.Name.Contains(named[8..].Trim(), StringComparison.OrdinalIgnoreCase)) : null;
            if (named.StartsWith("dungeon ", StringComparison.OrdinalIgnoreCase) && dungeon is null)
            { client.Send(Script2002.Chat($"No dungeon is named like {named[8..].Trim()}.")); return true; }
            var found = population.Actors.Values.Where(a => a.IsCreature && a.Health > 0 && !a.Temporary &&
                    (glyphOnly ? a.Glyph is not null && OutdoorGrid.IsOutdoor(a.At.Cell)
                     : dungeon is not null ? a.At.Cell >> 16 == dungeon.Landblock && OutdoorGrid.IsIndoor(a.At.Cell) && a.WardenOf is null
                     : byLevel > 0 ? a.Level == byLevel && OutdoorGrid.IsOutdoor(a.At.Cell) : a.Name.Contains(named, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(a => glyphOnly ? a.Maximum : dungeon is not null ? a.Id : 0)
                .ThenBy(a => WorldPopulation.Distance(here, a.At) is var d && float.IsFinite(d) ? d : float.MaxValue).FirstOrDefault();
            if (found is null)
            {
                client.Send(Script2002.Chat(glyphOnly ? "No living outdoor glyph hoarder is loaded." : $"No living creature named like {named} is in this world."));
                return true;
            }
            var far = WorldPopulation.Distance(here, found.At);
            var beside = OutdoorGrid.IsOutdoor(found.At.Cell)
                ? OutdoorGrid.Offset(found.At.Cell, found.At.X, found.At.Y, -HuntArrivalDistance, 0) is var (c, x, y) ? new Placement(c, x, y, found.At.Z, 64) : found.At
                // Indoors, in the creature's own room (what a room shows follows its own list of rooms it sees).
                : population.Surfaces.NearestGround(found.At with { X = found.At.X - 1.5f, Heading = 64 }) is { } near && near.Cell == found.At.Cell
                    ? near : found.At with { Heading = 64 };
            Relocate(client, beside);
            client.Send(Script2002.Chat($"Hunting grounds: {found.Name} (level {found.Level}, {found.Maximum} health) was " +
                                        $"{(float.IsFinite(far) ? $"{far:F0} metres away" : "far away")} (object 0x{found.Id:X16}). Select it and attack.", 8));
            return true;
        }
        var target = population.Actors.Values
            .Where(actor => actor.IsCreature && actor.Health > 0 &&
                            actor.Maximum is >= EasyCreatureMinimumHealth and <= EasyCreatureMaximumHealth &&
                            actor.Damage <= EasyCreatureMaximumDamage &&
                            (actor.At.Cell & 0xFFFF) is > 0 and <= 64 &&
                            (kinOnly ? !population.LootBundles.ContainsKey(actor.Entity) && population.LootKin.ContainsKey(actor.Entity)
                                     : population.LootBundles.ContainsKey(actor.Entity)))
            .OrderBy(actor => WorldPopulation.Distance(here, actor.At))
            .FirstOrDefault();
        if (target is null)
        {
            client.Send(Script2002.Chat("No easy creature that drops loot is loaded in these game files."));
            return true;
        }

        var distance = WorldPopulation.Distance(here, target.At);
        // Arrive just west of the creature, facing it (heading 64 is east).
        var (arrivalCell, arrivalX, arrivalY) = OutdoorGrid.Offset(target.At.Cell, target.At.X, target.At.Y, -HuntArrivalDistance, 0);
        var arrival = new Placement(arrivalCell, arrivalX, arrivalY, target.At.Z, 64);
        Relocate(client, arrival);
        var away = float.IsFinite(distance) ? $"{distance:F0} metres away" : "far away";
        client.Send(Script2002.Chat(
            $"Hunting grounds: {target.Name} (level {target.Level}, {target.Maximum} health) was {away}. Select it and attack.", 8));
        return true;
    }

    /// <summary>
    /// An item definition from a command's word: its number (47000FFA, 0x47000FFA), else the installed definition whose name holds
    /// the word (whole words first, then the shortest name), held in one of <paramref name="hands"/> (0x40 main, 0x80 off; 0: any).
    /// </summary>
    private uint? ItemDefinition(string word, uint hands, SavedCharacter? usableBy = null)
    {
        if (uint.TryParse(word.Replace("0x", "", StringComparison.OrdinalIgnoreCase), System.Globalization.NumberStyles.HexNumber, null, out var number) &&
            _world?.Population.ItemTemplates.ContainsKey(number) == true) return number;
        // Keyed by definition: an armoury piece's (0.4.77) is its own 4F0006xx, not the native base it is drawn as.
        var named = _world?.Population.ItemTemplates
            .Where(t => t.Value.Name.Contains(word, StringComparison.OrdinalIgnoreCase) && (hands == 0 || (t.Value.Mask & hands) != 0))
            // For @wield (build 201): first what the character can hold (its species and body, then its level), so "@wield bow" gives
            // each species its own kind; the rest as before.
            .OrderBy(t => usableBy is null ? 0 : !TreasureCatalog.UsableBy(t.Value, usableBy) ? 2 : t.Value.Requirements.Refusal(usableBy) is null ? 0 : 1)
            .ThenBy(t => t.Value.Name.Split(' ', '-').Any(w => w.Equals(word, StringComparison.OrdinalIgnoreCase)) ? 0 : 1)
            .ThenBy(t => t.Value.Name.Length).ThenBy(t => t.Key).Select(t => (uint?)t.Key).FirstOrDefault();
        return named;
    }
}
