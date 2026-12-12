using AC2RE.Definitions;

namespace MODAC2.Server;

internal sealed partial class GameServer
{
    private float _nextRegeneration;
    private float _nextBackup; // 0 until the first tick: the start-up copy is made by Program before the server runs
    private float _nextSpaceCheck; // 0: the first tick checks the room left for the saves
    private Placement Position(SavedCharacter character) => character.Position ?? CraftStart(character);

    private void RefreshScene(Connection client)
    {
        if (_world is null || client.Playing is not { } character || !client.SceneReady) return;
        var at = Position(character);
        // Players can select and examine objects the server adds to their scene. Use 300 m for that view, with the
        // closest 180 m taking priority when the scene reaches its actor cap. Keep an extra 15 m of range for shown objects.
        const float SightRadius = 300, NearRadius = 180, KeepBonus = 15, KeepRadius = SightRadius + KeepBonus;
        bool Shown(ulong id) => client.Visible.Contains(id);
        var actors = _world.Population.Near(at, KeepRadius, sight: true)
            .Select(a => (Actor: a, Metres: WorldPopulation.SightDistance(at, a.At)))
            .Where(x => x.Metres <= SightRadius || Shown(x.Actor.Id))
            .Select(x => (x.Actor, PriorityMetres: x.Metres - (Shown(x.Actor.Id) ? KeepBonus : 0)))
            .OrderBy(x => x.PriorityMetres > NearRadius)
            .ThenBy(x => x.Actor.Temporary ? 0 : x.Actor.IsNpc || x.Actor.IsPortal || x.Actor.IsLifestone ? 1 : 2)
            .ThenBy(x => x.PriorityMetres)
            .Take(256).Select(x => x.Actor).ToDictionary(a => a.Id);
        var peers = _clients.Values
            .Where(other => other != client && other.SceneReady && other.Playing is not null)
            .Where(other => WorldPopulation.SightDistance(at, Position(other.Playing!)) <= (Shown(other.Playing!.Id) ? KeepRadius : SightRadius))
            .ToArray();
        var desired = actors.Keys.ToHashSet();
        if (client.RecipeBook is { } book) desired.Add(book.Id);
        foreach (var peer in peers)
        {
            desired.Add(peer.Playing!.Id);
            foreach (var item in peer.Playing.Items.Where(item => Apparel.IsHand(item.Equipped))) desired.Add(item.Id);
        }
        // A relocation clears the combat target, not the game's selection or examine panel. Keep their objects until
        // the client changes them, even across a distant portal, rather than destroying them under the open UI.
        foreach (var held in new[] { client.ClientSelection, client.Examined })
            if (held != 0 && client.Visible.Contains(held)) desired.Add(held);
        foreach (var held in new[] { client.Target, client.OpenLoot })
        {
            if (held == 0 || !client.Visible.Contains(held) || desired.Contains(held)) continue;
            var place = _world.Population.Actors.TryGetValue(held, out var heldActor) ? heldActor.At
                : _clients.Values.FirstOrDefault(c => c.Playing?.Id == held && c.SceneReady) is { Playing: { } other } ? Position(other) : null;
            if (place is not null && WorldPopulation.FrameDistance(at, place) <= 400) desired.Add(held);
        }
        // Just after a relocation the old scene stays (TravelGameplay.OldSceneSeconds); the next refresh after that takes it away.
        // A scene is made and taken away in steps (Networking grade 4, 2 December 2026, your "after fix the loading issue of its zoning in the game, it freezes momentarily"): up to 256 objects
        // created in one burst on arrival, and as many destroyed in one burst five seconds later, are what the game builds and takes down in one frame, a stall that a slower PC feels as
        // a freeze. The nearest come first (the order above: world event creatures, then people, portals and lifestones, then the rest by distance), a few at a time, and the next step
        // follows a tenth of a second later, not a second.
        var burstPending = false;
        if (Elapsed >= client.KeepSceneUntil)
        {
            var taken = 0;
            foreach (var id in client.Visible.Where(id => !desired.Contains(id)).ToList())
            {
                if (taken >= SceneDestroysPerStep) { burstPending = true; break; }
                client.Send(DestroyObject(id)); client.Visible.Remove(id); taken++;
            }
        }
        var made = 0;
        foreach (var actor in actors.Values)
            if (!client.Visible.Contains(actor.Id))
            {
                if (made >= SceneCreatesPerStep) { burstPending = true; break; }
                made++;
                client.Visible.Add(actor.Id);
                client.SceneLifetimes.Track(actor.Id);
                client.Send(actor.Create(_world.Population.TargetGlowEffect));
                if (actor.IsCreature && actor.Health > 0 && client.Target == actor.Id) SyncTargetGlow(actor, client);
                if (actor.IsCreature && actor.Health == 0)
                    client.Send(new RawMessage(0x1006A, OrderingType.VISUAL_ORDERED, Script2002.Build(data =>
                    { data.Write(actor.Id); data.Write(actor.Instance); data.Write((ushort)0); data.Write(0x102u); data.Write(0u); })));
            }
        foreach (var peer in peers)
        {
            var other = peer.Playing!;
            if (!client.Visible.Add(other.Id)) continue;
            // The object's description carries its visual sequence where it stands now and its combat mode, so this viewer's
            // next number is everyone's next number (a separate mode message with the current number would look old).
            client.Send(new RawMessage(Op.CreateObject, OrderingType.UNORDERED,
                _world.CreateObject(other, Position(other), other.Instance, peer.BehaviorStamp, peer.CombatMode, crown: !Crownless(client))));
            // PlayerDesc has no target id: it finishes the viewer's own login, not the peer's spawn.
            // Held items are objects of their own; worn clothing is part of the body the CreateObject above describes.
            foreach (var item in other.Items.Where(item => Apparel.IsHand(item.Equipped)))
                if (client.Visible.Add(item.Id)) client.Send(Script2002.Item(other, item));
            ScheduleWarmup(client, other.Id);
            // The level takes the next number: to the player and to all who see them, this viewer included.
            if (peer.SceneReady) BroadcastLevel(peer);
        }
        client.NextScene = Elapsed + (burstPending ? SceneStepSeconds : 1);
        GreetNearby(client);
    }

    /// <summary>How many objects a step of the scene makes or takes away, and the pause before the next step while there are more.</summary>
    /// <summary>(MODAC2_SCENE_STEP=n sets the number of objects made per step; 100000 makes the whole scene at once, as before build 129.)</summary>
    internal static readonly int SceneCreatesPerStep = int.TryParse(Environment.GetEnvironmentVariable("MODAC2_SCENE_STEP"), out var sceneStep) && sceneStep > 0 ? sceneStep : 16;
    internal static readonly int SceneDestroysPerStep = Math.Max(24, SceneCreatesPerStep * 3 / 2);
    internal const float SceneStepSeconds = 0.1f;

    /// <summary>
    /// The game's "I do not have this object" (ClientForceCreate) in the world: if the server shows that object to this game (another player standing in sight, or a creature or person), its
    /// creation is sent again as the object stands now. Logged once per object per session, and answered at most a few times a second so a game that asks for something it will never draw
    /// cannot be fed in a loop.
    /// </summary>
    private void AnswerForceCreate(Connection client, ulong id)
    {
        if (_world is null || client.Playing is null) return;
        var peerConnection = _clients.Values.FirstOrDefault(other => other != client && other.SceneReady && other.Playing?.Id == id);
        var shown = client.Visible.Contains(id);
        var what = peerConnection is not null ? $"the player {peerConnection.Playing!.Name}" : _world.Population.Actors.TryGetValue(id, out var named) ? named.Name : "something unknown";
        if (client.ReportedForceCreates.Add(id))
            Log.Info($"'{client.Account}' ({client.Playing.Name}) says its game does not have object 0x{id:X16} ({what}); the server {(shown ? "shows it to that game, and sends it again" : "does not show it to that game")}.");
        if (!shown || Elapsed < client.NextForceCreateAnswer) return;
        client.NextForceCreateAnswer = Elapsed + 0.25f;
        if (peerConnection?.Playing is { } peer)
            client.Send(new RawMessage(Op.CreateObject, OrderingType.UNORDERED,
                _world.CreateObject(peer, Position(peer), peer.Instance, peerConnection!.BehaviorStamp, peerConnection.CombatMode, crown: !Crownless(client))));
        else if (_world.Population.Actors.TryGetValue(id, out var actor))
        {
            client.SceneLifetimes.Track(actor.Id);
            client.Send(actor.Create(_world.Population.TargetGlowEffect));
        }
    }

    private ushort ObjectInstance(ulong id)
    {
        if (_world?.Population.Actors.TryGetValue(id, out var actor) == true) return actor.Instance;
        foreach (var peer in _clients.Values)
        {
            if (peer.Playing is not { } character) continue;
            if (character.Id == id) return character.Instance;
            if (character.Items.FirstOrDefault(item => item.Id == id) is { } owned) return owned.InstanceFor(character);
        }
        return 1;
    }

    private RawMessage DestroyObject(ulong id) => DestroyObject(id, ObjectInstance(id));

    private static RawMessage DestroyObject(ulong id, ushort instance) => new(0x100C2, OrderingType.UNORDERED,
        Script2002.Build(data => { data.Write(id); data.Write(instance); data.Write((ushort)0); }));

    /// <summary>
    /// The jump a game's position pack carries (Networking grade 4, 2 December 2026, your "both players see each other running and idle, but the actions are not working, such as jump not
    /// sighted"). The client's CPositionPack (AC2RE) holds, after the motion word, a flag word (JUMP 0x2, CANCELMOVETO 0x4), four stamps (instance, teleport, forced position, move-to: at 36 to
    /// 43) and, when the jump flag is set, the jump velocity (three floats at 44). Until build 128 the relay told every other game "on the ground" and dropped the jump, so no player ever
    /// saw another leave the ground. Null when the game did not jump (or the velocity is not a number); the speed is held to what a body can do.
    /// </summary>
    private (float X, float Y, float Z)? ReadJump(Connection client, SavedCharacter moving, byte[] payload)
    {
        if (payload.Length < 36) return null;
        var flags = BitConverter.ToUInt32(payload, 32);
        // Each flag word a game sends is noted once, so that the log says what the real game's packs hold (the first real jump gives the velocity and the units).
        if (client.PositionFlagsSeen.Add(flags))
        {
            var meaning = ((flags & 2) != 0 ? "jump" : "no jump") + ((flags & 4) != 0 ? ", cancel move-to" : "");
            Log.Info($"Movement: {moving.Name}'s game sends position packs with flag word 0x{flags:X} ({meaning}), {payload.Length} bytes.");
        }
        if ((flags & 2) == 0 || payload.Length < 56) return null;
        var v = (X: BitConverter.ToSingle(payload, 44), Y: BitConverter.ToSingle(payload, 48), Z: BitConverter.ToSingle(payload, 52));
        if (!float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(v.Z)) return null;
        var speed = MathF.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
        const float MostMetresPerSecond = 40;
        if (speed > MostMetresPerSecond) { var k = MostMetresPerSecond / speed; v = (v.X * k, v.Y * k, v.Z * k); }
        client.AirborneUntil = Elapsed + Math.Clamp(2 * MathF.Max(0, v.Z) / 9.8f, 0.4f, 2.0f); // up and down again under gravity
        if (client.JumpsNoted < 6)
        {
            client.JumpsNoted++;
            Log.Info($"Jump: {moving.Name}'s game reported a jump, velocity ({v.X:0.00}, {v.Y:0.00}, {v.Z:0.00}) m/s (flag word 0x{flags:X}, {payload.Length} bytes); " +
                     $"{_clients.Values.Count(o => o != client && o.SceneReady && o.Visible.Contains(moving.Id))} other player(s) see it.");
        }
        return v;
    }

    // (research only: MODAC2_POSITION_TRACE=600 logs the first 600 position packs the games send, whole: how the real game's jump was recorded, 2 December 2026)
    private static readonly int PositionTraceLines = int.TryParse(Environment.GetEnvironmentVariable("MODAC2_POSITION_TRACE"), out var traceLines) ? traceLines : 0;
    private int _positionsTraced;

    /// <summary>How many times, how soon and how often a player who has just appeared in another player's game is told where they stand (see <see cref="TickWarmups"/>).</summary>
    private const int WarmupRelays = 6;
    private const float WarmupFirstSeconds = 0.5f, WarmupEverySeconds = 0.25f;

    /// <summary>
    /// The position message another player's game is told of this player (ECM_Physics RecvEvt_Position, PositionPack). Another game applies a position only when its position stamp is newer than
    /// the last it has for them (the position pack's stamps, as for a creature: BroadcastCreaturePosition). The mover's own PositionStamp moves only with a move the server makes, so a player
    /// walking was relayed with the same stamp every time and every step after the first was ignored: the other game showed them standing where it first saw them (the real-game
    /// second-player check, 2 December 2026; the two-laptop test). So every relayed move, the server's own included, takes the next relay stamp, with the mover's current forced and teleport
    /// stamps as before.
    /// </summary>
    private RawMessage PlayerPositionMessage(Connection moving, SavedCharacter character, Placement position, uint motion, (float X, float Y, float Z)? jump)
    {
        if (++moving.RelayStamp == 0) moving.RelayStamp = 1;
        var relayStamp = moving.RelayStamp;
        return new RawMessage(0x10086, OrderingType.UNORDERED, Script2002.Build(data =>
        {
            data.Write(character.Id); data.Write(character.Instance); data.Write((ushort)0);
            data.Write(moving.ClientTime); data.Write(position.Cell);
            data.Write(position.X); data.Write(position.Y); data.Write(position.Z);
            // The pack's flags (PositionPack, AC2RE; the real game's own jumps replayed to another real game, 2 December 2026): JUMP 0x2 with the jump velocity after the stamps, CONTACT 0x4 on
            // the ground. A jump leaves the ground; the reports that follow, until the landing the jump's own arc gives (AirborneUntil), say "not in contact" as the real game's do, so the
            // other game lets the body fly its arc.
            data.Write(motion); data.Write(jump is not null ? 2u : Elapsed < moving.AirborneUntil ? 0u : 4u);
            data.Write(relayStamp); data.Write(moving.ForceStamp); data.Write(moving.TeleportStamp);
            if (jump is { } j) { data.Write(j.X); data.Write(j.Y); data.Write(j.Z); }
            data.Write((ushort)0); // the pack is aligned to four bytes
        }));
    }

    /// <summary>
    /// A player who has just appeared in another player's game, or was placed there by a teleport, is told to that game's viewer again and again for a moment (Networking grade 4, 2 December
    /// 2026, your "both players see each other running and idle, but the actions are not working, such as jump not sighted"). Played to the real game, a jump the other player reports is drawn
    /// (the flag word 2 and the velocity after the stamps, then the arc as the game sends it every 200 ms) except the first one after the body was placed: that one is dropped, as it is
    /// when the body was told its position once and then left alone; told six times 250 ms apart (or once a second for 8 s), the first jump is drawn, and the effect lasts (a jump after
    /// 20 s of quiet is drawn). The real game sends nothing while it stands, so the server tells for it. A player who is moving tells their own positions, and one in the air is not told as standing.
    /// </summary>
    private void ScheduleWarmup(Connection viewer, ulong subjectId) =>
        viewer.Warmups[subjectId] = new Connection.PositionWarmup { Left = WarmupRelays, At = Elapsed + WarmupFirstSeconds };

    private void ScheduleWarmups(Connection subject)
    {
        if (subject.Playing is not { } character) return;
        foreach (var viewer in _clients.Values)
            if (viewer != subject && viewer.SceneReady && viewer.Visible.Contains(character.Id)) ScheduleWarmup(viewer, character.Id);
    }

    private void TickWarmups(Connection viewer, float elapsed)
    {
        foreach (var pair in viewer.Warmups.ToArray())
        {
            var warmup = pair.Value;
            if (elapsed < warmup.At) continue;
            var subject = _clients.Values.FirstOrDefault(c => c.SceneReady && c.Playing?.Id == pair.Key);
            if (subject?.Playing is not { } character || !viewer.Visible.Contains(pair.Key)) { viewer.Warmups.Remove(pair.Key); continue; }
            warmup.At = elapsed + WarmupEverySeconds;
            if (elapsed - subject.LastRelayAt >= 0.3f && elapsed >= subject.AirborneUntil)
            {
                // standing where the server has them, facing as they last faced
                viewer.Send(PlayerPositionMessage(subject, character, Position(character), (subject.LastMotion & 0xFF000000u) | 0x007F7F7Fu, null));
                if (_relayNow && viewer.Connected) viewer.Flush(_gameSocket, WireTime, Elapsed);
            }
            if (--warmup.Left <= 0) viewer.Warmups.Remove(pair.Key);
        }
    }

    private void BroadcastPlayerPosition(Connection moving, Placement position, uint motion, (float X, float Y, float Z)? jump = null)
    {
        if (moving.Playing is not { } character) return;
        moving.LastMotion = motion; moving.LastRelayAt = Elapsed;
        var message = PlayerPositionMessage(moving, character, position, motion, jump);
        foreach (var observer in _clients.Values)
            if (observer != moving && observer.SceneReady && observer.Visible.Contains(character.Id))
            {
                observer.Send(message);
                // Relayed as it arrived (RelayPositionsNow): out at once, not at the end of the beat.
                if (_relayNow && observer.Connected) observer.Flush(_gameSocket, WireTime, Elapsed);
            }
    }

    /// <summary>Gives experience, with what worn items add (<see cref="WornExperienceBonus"/>); returns what was given, so that what
    /// the chat says is what the game counts and floats (0.4.67, your "the damage is doing more than indicated in the chat box, of
    /// floating damage numbers and floating experience gain": a kill told its experience without the Hollow Crown's 5%).</summary>
    private uint AwardExperience(Connection client, SavedCharacter character, uint amount, bool save = true, bool rated = true)
    {
        if (amount == 0) return 0;
        // The world's experience rate (rules.json, ServerRules.cs); the development aids give exactly what was asked (rated: false).
        if (rated) amount = ServerRules.Current.ScaleExperience(amount);
        amount = GrantExperience(client, character, amount);
        // Keep the player, patron and pass-up total in the same save.
        PassUpExperience(character, amount);
        if (save) _characters.Save();
        return amount;
    }

    private uint GrantExperience(Connection? client, SavedCharacter character, uint amount)
    {
        if (amount == 0) return 0;
        // Worn items that add experience (the Hollow Crown: 5%), and Wisdom (0.4.69), at most doubling it.
        var bonus = Math.Min(100, WornExperienceBonus(character) + CharacterAttributes.ExperiencePercent(character.Attributes));
        if (bonus > 0) amount = (uint)Math.Min(uint.MaxValue, amount + (ulong)amount * (uint)bonus / 100);

        var previous = PlayerProgression.ForNumber(character.Level);
        // Experience paying back a skill that is being untrained is available to spend again but is not new experience.
        var repaid = RepayUntraining(client, character, amount);
        character.Experience = checked(character.Experience + (amount - repaid));
        character.AvailableExperience = checked(character.AvailableExperience + amount);
        // Vitae lost to deaths comes back as experience is earned (the experience still counts in full).
        if (character.VitaePenalty > 0)
        {
            var span = PlayerProgression.ForNumber(character.Level + 1).Experience - previous.Experience;
            var (penalty, progress, regained) = Vitae.Earn(character.VitaePenalty, character.VitaeProgress, amount, Vitae.PointCost(span));
            character.VitaePenalty = penalty; character.VitaeProgress = progress;
            if (regained > 0)
                client?.Send(Script2002.Chat(penalty == 0 ? "Your Vitae is at 100%. You are currently at full vitae." : $"Your Vitae is at {Vitae.Percent(penalty)}.", 8));
        }
        var current = PlayerProgression.ForExperience(character.Experience);
        if (current.Number > previous.Number) ApplyLevelGain(client, character, previous, current);

        if (client is not null)
        {
            Script2002.SendVitals(client, character);
            Script2002.SendExperience(client, character);
        }
        return amount;
    }

    /// <summary>A character's new level (from <see cref="AwardExperience"/>, and <c>@maxlevel</c>): its skill credits, maximums, bars, the news and the cheer.</summary>
    private void ApplyLevelGain(Connection? client, SavedCharacter character, PlayerLevel previous, PlayerLevel current)
    {
        character.SkillCredits = checked(character.SkillCredits + current.SkillCredits - previous.SkillCredits);
        // What was missing from the (vitae-adjusted) maximum stays missing after the maximum rises.
        var missingHealth = character.HealthCap - Math.Min(character.Health, character.HealthCap);
        var missingVigor = character.VigorCap - Math.Min(character.Vigor, character.VigorCap);
        character.Level = current.Number;
        character.MaxHealth = current.Health;
        character.MaxVigor = current.Vigor;
        client?.Send(Script2002.Chat($"You reached level {current.Number}!", 8));
        // 5 attribute points a level (CharacterAttributes), before the bars are filled: Endurance and Will raise the maximums too.
        RaiseAttributes(client, character);
        if (character.Health > 0)
            character.Health = character.HealthCap > missingHealth ? character.HealthCap - missingHealth : 1;
        if (character.Vigor > 0)
            character.Vigor = character.VigorCap > missingVigor ? character.VigorCap - missingVigor : 1;
        if (client is null) return;
        client.Send(Script2002.Skills(character));
        if (client.SceneReady) BroadcastLevel(client);
        Celebrate(client); // the victory cheer and a minute of sparkles (CelebrationGameplay.cs)
        // The bar is drawn from the experience against the level: once the new level is in, the experience again.
        client.ExperienceAgainAt = Elapsed + 0.75f;
    }

    /// <summary>The percent of experience worn items add (the Hollow Crown: 5), at most 100.</summary>
    private static int WornExperienceBonus(SavedCharacter character) =>
        Math.Clamp(character.Items.Where(i => i.Equipped != 0).Sum(i => Math.Max(0, i.ExperienceBonus)), 0, 100);

    /// <summary>
    /// A player's level as the object's public (visual) stat 0x12E (Level). The 2002 game's target panel and experience bar take
    /// the level from the object itself, which starts from the player record 0x8100110F; that record has no level (a creature's
    /// has: the Tanglefoot Vermin's 0x81000F81 holds 0x12E = 6), and the private copy in the description and in 0x10069 does not
    /// reach them, so without this the game shows every player at level 1 and the experience bar stops at 100%. It takes the
    /// next number of the object's one visual sequence (<see cref="Connection.BehaviorStamp"/>), so it must go to everyone who
    /// sees the player (<see cref="BroadcastLevel"/>), and only once the game has the object (from the scene being drawn on).
    /// </summary>
    internal static RawMessage VisualLevel(Connection owner)
    {
        var character = owner.Playing!;
        var stamp = ++owner.BehaviorStamp;
        return new(0x1006A, OrderingType.VISUAL_ORDERED, Script2002.Build(data =>
        {
            data.Write(character.Id); data.Write(character.Instance); data.Write(stamp); data.Write(0x12Eu); data.Write(character.Level);
        }));
    }

    /// <summary>Tells the player and everyone who sees them the player's level (see <see cref="VisualLevel"/>).</summary>
    private void BroadcastLevel(Connection client) => BroadcastPlayer(client, VisualLevel(client));

    private static RawMessage Mode(SavedCharacter character, ushort stamp, uint mode) =>
        new(0x10082, OrderingType.VISUAL_ORDERED, Script2002.Build(data =>
        {
            data.Write(character.Id); data.Write(character.Instance); data.Write(stamp); data.Write(mode);
        }));

    private void SetCombat(Connection client, bool active)
    {
        if (active) StopMusic(client);
        if (active && client.Playing!.Health == 0) { client.Send(Script2002.Chat("You cannot fight while dead.")); return; }
        client.Attacking = active; client.OutOfRangeSaid = false;
        SetPlayerMode(client, active ? WeaponMode(client.Playing!) : PeaceMode);
        client.Send(Script2002.Call(0x8204001B, Script2002.Build(data => Script2002.Integer(data, active ? 1u : 0u))));
    }

    private void Select(Connection client, ulong id)
    {
        if (SelectSalvageTarget(client, id)) id = 0;
        client.ClientSelection = id;
        ChangeTarget(client, id);
        if (client.Playing?.Id == id)
        {
            // Not the selection message (0x8212002C) for one's own character: the 2002 game answers that one by building a request
            // to the server from the message's vitals object (WM_Player 0x2C, CPlayer 0x34, CM_Character 0xB), and crashed doing it
            // (ac2client.exe+0x4F740, an object reference not found: the real-game check of 30 November, a player clicking their own
            // character). Its own bars are kept by the vitals update.
            Script2002.SendVitals(client, client.Playing);
        }
        else if (_world?.Population.Actors.TryGetValue(id, out var actor) == true && client.Visible.Contains(id))
        {
            // A creature's or person's vigor: a player's of its level, in Kingsland's units (KingslandScale.ActorVigor).
            var living = actor.IsCreature || actor.IsNpc;
            var vigor = living ? KingslandScale.ActorVigor(actor.Level) : 0;
            client.Send(Script2002.Selection(id, living ? actor.Health : 0, living ? actor.Maximum : 1, vigor, vigor));
        }
        else if (client.Visible.Contains(id) && _clients.Values.FirstOrDefault(other => other != client && other.Playing?.Id == id)?.Playing is { } peer)
            client.Send(Script2002.Selection(id, peer.Health, peer.HealthCap, peer.Vigor, peer.VigorCap));
    }

    private void ChangeTarget(Connection client, ulong id)
    {
        var old = client.Target;
        if (old == id) return;
        client.Target = id;
        if (_world is null) return;
        if (_world.Population.Actors.TryGetValue(old, out var previous) && previous.IsCreature) SyncTargetGlow(previous, client);
        if (_world.Population.Actors.TryGetValue(id, out var selected) && selected.IsCreature) SyncTargetGlow(selected, client);
    }

    private void SyncTargetGlow(WorldActor actor, Connection? changed = null)
    {
        if (_world?.Population.TargetGlowEffect is null) return;
        var stamp = ++actor.VisualStamp;
        foreach (var observer in _clients.Values.Where(c => c.Playing is not null && c.Visible.Contains(actor.Id)))
            if (changed is null ? observer.Target == actor.Id : observer == changed)
                observer.Send(TargetGlow.Message(actor, stamp, actor.Health > 0 && observer.Target == actor.Id));
            else
                observer.Send(new RawMessage(0x1006A, OrderingType.VISUAL_ORDERED, Script2002.Build(data =>
                { data.Write(actor.Id); data.Write(actor.Instance); data.Write(stamp); data.Write(0x102u); data.Write(actor.Health); })));
    }

    private bool Attack(Connection client, uint skill = 0) => Attack(client, skill, out _);

    /// <summary>An attack on the selected creature. <paramref name="struck"/> is the creature when the blow landed and it lives on.</summary>
    private bool Attack(Connection client, uint skill, out WorldActor? struck)
    {
        struck = null;
        if (_world is null || !client.SceneReady || client.Playing is not { } character || character.Health == 0) return false;
        if (Elapsed < client.StunnedUntil) return false;
        if (Elapsed < client.NextAttack) { if (skill != 0) client.Send(Script2002.Chat("Wait for your previous attack to finish.")); return false; }
        // A duel opponent selected: player against player (DuelGameplay.cs); otherwise only creatures can be attacked.
        if (TryAttackDuelOpponent(client, character, skill, out var duelAttacked)) return duelAttacked;
        // Another player selected, outside a duel: Kingsland's PvP rules decide (PvpGameplay.cs).
        if (TryAttackPlayer(client, character, skill, out var pvpAttacked)) return pvpAttacked;
        // A vault's story shard attacked: its vision instead (VaultShardGameplay.cs).
        if (TouchShard(client, character, client.Target)) return false;
        if (!_world.Population.Actors.TryGetValue(client.Target, out var actor) || !client.Visible.Contains(actor.Id) || !actor.IsCreature || actor.Health == 0)
        {
            client.Attacking = false;
            client.Send(Script2002.Chat("Select a living enemy to attack.")); return false;
        }
        var mode = WeaponMode(character);
        var basic = character.Species switch
        {
            SpeciesType.Human => mode == 0x41000011 ? 0x60u : mode == 0x41000010 ? 0xCFu : 0xB0u,
            SpeciesType.Lugian => mode == 0x41000011 ? 0x111u : mode == 0x41000015 ? 0x1A0u : 0x166u,
            _ => mode == 0x41000011 ? 0x2A0u : mode == 0x41000010 ? 0x316u : 0x2CCu
        };
        // The game's attack button for the weapon's own skill (a sword's 0xB0, a staff's Mind Lash 0x60, a bow's 0xCF) is the
        // weapon's basic attack, as auto-attack is: the race's auto-attack story and reach. Before 0.4.53 it was taken as the skill
        // itself, so a staff reached only Mind Lash's 3 m (your "the attacks on sword and staff" do not work, "the bow does").
        // The button keeps its skill's own damage bonus (asked).
        var asked = skill;
        if (skill == basic) skill = 0;
        var known = _world.Population.Skills.TryGetValue(skill == 0 ? basic : skill, out var definition);
        var behavior = skill != 0 && _world.Population.Skills.TryGetValue(skill, out var active) && active.Behavior != 0
            ? active.Behavior : BasicBehavior(mode);
        // A skill with attack hooks, or a basic attack (the species' own auto-attack for the weapon), gets its story after the roll,
        // with its hooks and the result, so the game draws its effects: a spell's glow and bolt since 0.4.51, a blow's sparks and
        // flinch, an arrow's flight since 0.4.52 (SpellStory).
        var spell = StoryFor(client, character, skill, mode, ref behavior);
        // A basic attack reaches as far as the auto-attack does in the 2002 data (a staff's bolt 20 m, not Mind Lash's 1 m). Every
        // attack reaches at least PlayerReach: creatures strike from up to 4 m (CreatureRoles.MeleeReach), and a sword that reached
        // only 3 m could not answer them (0.4.53, your "the sword is very hard to attack").
        var range = skill == 0 && spell is not null ? Math.Max(PlayerReach, spell.Range) : known ? Math.Max(PlayerReach, definition!.Range) : PlayerReach;
        if (WorldPopulation.Distance(Position(character), actor.At) > range)
        {
            // Out of reach in a fight: the auto-attack waits and strikes again once the target is back in reach (a creature that fled
            // and turns at bay, 0.4.53), said once. A skill used out of reach is refused.
            if (skill == 0 && client.Attacking)
            {
                if (!client.OutOfRangeSaid) { client.Send(Script2002.Chat("Your target is out of range.")); client.OutOfRangeSaid = true; }
                client.NextAttack = Elapsed + 0.5f;
                return false;
            }
            client.Send(Script2002.Chat("Your target is out of range.")); client.Attacking = false; return false;
        }
        client.OutOfRangeSaid = false;
        var visual = Appearance.Find(character.Species, character.Sex)!.Visual;
        if (!_world.Population.Animations.Supports(visual, mode, behavior))
        {
            client.Attacking = false;
            client.Send(Script2002.Chat("Equip a weapon that supports this attack before using it."));
            return false;
        }
        // Attacked, the creature turns on its attacker, angry (Provoke: its stance and taunt when it was not yet fighting).
        client.NextAttack = Elapsed + AttackInterval(character); Provoke(actor, character.Id);
        // Attacking ends the arrival grace: it shields someone still arriving, not someone already fighting.
        client.ProtectedUntil = Math.Min(client.ProtectedUntil, Elapsed);
        if (client.CombatMode != mode) SetPlayerMode(client, mode);
        // A basic attack in magic mode names its basic spell (the species' basic magic skill), so the game draws the spell's
        // own visual effect, not the casting motion alone (0.4.48, your "fix spells to show an effect of 3d animation").
        var story = skill == 0 && mode == 0x41000011 && definition is not null ? basic : skill;
        if (spell is null) BroadcastPlayer(client, AttackStory(character, ++client.BehaviorStamp, behavior, actor.Id, story));
        var ratings = CombatRatings(mode);
        if (!CombatRules.PlayerHits(character, actor, ratings.Attack, ratings.Defense))
        {
            if (spell is not null) BroadcastPlayer(client, SpellStory(character.Id, character.Instance, ++client.BehaviorStamp, behavior, actor.Id, spell, MissResult, MainWeaponId(character)));
            client.Send(Script2002.Chat($"Your attack misses {actor.Name}.", 2));
            if (skill == 0) StrikeOffhand(client, character, actor);
            return true;
        }
        var normal = EffectDamage(character.Effects, BalancedPlayerDamage((uint)(8 + character.Level * 2 + (asked == 0 ? 0 : character.Skills.GetValueOrDefault(asked) * 3)) + CraftWeaponBonus(character)));
        var critical = RollCritical(skill != 0 && definition?.Id == skill && definition.CriticalStrikes, CharacterAttributes.CriticalBonus(character.Attributes));
        // The blow in the game's own units, on Kingsland's curve at the striker's level, in whole points (KingslandScale): the
        // number told, floated and taken off the creature's health.
        var dealt = WeaponBlow(character, critical ? CriticalHits.Damage(normal) : normal, MainHand(character)) * CreatureVulnerabilityFactor(actor.Effects) * SlayerFactor(client, actor);
        // A starting weapon's own 1 to 2 (Weapons.Fixed) is the same at every level; its critical blow is still one more or half again.
        if (critical && !character.GameMaster && Weapons.Fixed(MainHand(character))) dealt = CriticalHits.Damage((uint)dealt);
        // An elemental squire sword (ArmouryGameplay.cs, 0.4.77) adds a fifth of the blow as its element's damage, in the number
        // floated and the line told: every blow struck with it (the auto-attack's story and its skills too), never a spell.
        var (extra, element) = mode != 0x41000011 ? ElementalShare(character, MainHand(character), dealt) : (0d, MODAC2.WorldCraft.ArmouryElement.None);
        dealt += extra;
        var damage = KingslandScale.Points(actor.Health, dealt);
        var elemental = extra > 0 ? Math.Min(KingslandScale.Points(uint.MaxValue, extra), damage) : 0;
        var elementWords = elemental > 0 ? $" ({KingslandScale.Shown(elemental)} {MODAC2.WorldCraft.ArmouryCatalog.Describe(element)})" : "";
        // The attack's story carries the number when its skill has a damage hook (0.4.67): the game tells it in its own line and
        // floats it as the blow lands, where it said "for 0 points of damage" before. A story that cannot carry it leaves the
        // number to the creature's own damage story, as before.
        var carried = spell is not null && damage > 0 && CarriesHealth(spell);
        if (spell is not null)
            BroadcastPlayer(client, SpellStory(character.Id, character.Instance, ++client.BehaviorStamp, behavior, actor.Id, spell,
                critical ? CriticalResult : HitResult, MainWeaponId(character), carried ? -KingslandScale.Floating(damage) : 0));
        // On a development world every blow is written down (the real-game check compares it with what the game shows, 0.4.67).
        if (_devCommands) Log.Info($"Blow: {character.Name} hits {actor.Name} for {damage} ({(critical ? "critical, " : "")}rolled {dealt:0.##}, skill 0x{skill:X}{(carried ? ", told by the story" : "")}); health {actor.Health} -> {actor.Health - damage} of {actor.Maximum}.");
        actor.Health -= damage; RecordDamage(actor, character, damage);
        MaybeSever(actor, damage, critical); // a hard blow on a humanoid cuts something off (BodyPartsGameplay.cs)
        if (!carried) ShowCreatureDamage(actor, character.Id, -KingslandScale.Floating(damage));
        if (damage > 0) SendCreatureHealth(actor);
        client.Send(Script2002.Chat(critical ? $"Critical hit! You hit {actor.Name} for {KingslandScale.Shown(damage)} damage{elementWords}." : $"You hit {actor.Name} for {KingslandScale.Shown(damage)} damage{elementWords}.", 2));
        if (actor.Health == 0) DefeatCreature(client, character, actor);
        else struck = actor;
        if (skill == 0 && actor.Health > 0) StrikeOffhand(client, character, actor);
        if (skill != 0 && definition is not null) AreaAttack(client, character, definition, actor, normal);
        return true;
    }

    /// <summary>A creature's health for everyone who sees it: the bar over it and, for those who have it selected, the panel.</summary>
    private void SendCreatureHealth(WorldActor actor)
    {
        // A public stat takes the creature's next visual number like its other visual updates (a 0 would look old once it fought).
        var stamp = ++actor.VisualStamp;
        Broadcast(actor, new RawMessage(0x1006A, OrderingType.VISUAL_ORDERED, Script2002.Build(data =>
        {
            data.Write(actor.Id); data.Write(actor.Instance); data.Write(stamp); data.Write(0x102u); data.Write(actor.Health);
        })));
        foreach (var observer in _clients.Values.Where(c => c.Playing is not null && c.Target == actor.Id && c.Visible.Contains(actor.Id)))
            observer.Send(Script2002.Selection(actor.Id, actor.Health, actor.Maximum, KingslandScale.ActorVigor(actor.Level), KingslandScale.ActorVigor(actor.Level)));
    }

    /// <summary>A player defeated a creature (a blow, or one of their skill's effects): gold, experience, hunts, loot, events.</summary>
    private void DefeatCreature(Connection killer, SavedCharacter killerCharacter, WorldActor actor)
    {
        // The kill goes to whoever did the most damage this life (KillCredit.cs), not simply to the killing blow.
        var (client, character) = KillCredit(actor, killer, killerCharacter);
        actor.DamageBy.Clear();
        CreatureDies(actor);
        character.Gold += Math.Max(1, actor.Level);
        // Shared with fellows nearby (Kingsland's rule); all of it when alone. What the killer was given is what the chat says.
        var earned = AwardKillExperience(client, character, actor);
        RecordHuntKill(client, character, actor);
        AwardKingdomPoints(client, character, Math.Max(1, actor.Level / KingdomContent.KillLevelDivisor)); // KingdomGameplay.cs
        var lootCount = DropCorpseLoot(actor, character, out var lootGold);
        var glyph = DropGlyph(actor, character); // a hoarding creature's vault glyph, now and then (GlyphGameplay.cs)
        if (glyph) lootCount++;
        if (DropQuestItem(client, character, actor)) lootCount++; // a collect quest's item, for whoever is on it (QuestGameplay.cs)
        lootCount += DropExcavationLoot(client, character, actor); // a seal fragment or an Emblem of Order (CragstoneExcavation.cs)
        killer.Attacking = false;
        var worn = WornExperienceBonus(character); var wisdom = CharacterAttributes.ExperiencePercent(character.Attributes);
        var boosted = (CommunityExperience() > 1 ? $" ({CommunityExperience():0.##}x: {ExperienceSource()})" : "") +
                      (worn > 0 ? $" (+{worn}% from what you wear)" : "") + (wisdom > 0 ? $" (+{wisdom}% from your Wisdom)" : "");
        client.Send(Script2002.Chat(lootCount > 0
            ? $"You defeated {actor.Name}, earned {earned} experience{boosted}, and found loot on its corpse."
            : $"You defeated {actor.Name} and earned {earned} experience{boosted}.", 8));
        if (lootGold > 0)
        {
            client.Send(Script2002.Chat($"You find {lootGold} pyreal gold on {actor.Name}'s corpse.", 8));
            Script2002.SendVitals(client, character); // the purse with it (1.0.4: it showed only the kill's gold until the next update)
        }
        if (glyph) client.Send(Script2002.Chat($"It hoarded {VaultGlyphs.WithArticle(actor.Glyph!)}: it is on its corpse. (@glyphs says which vault it opens.)", 8));
        if (!ReferenceEquals(client, killer))
            killer.Send(Script2002.Chat($"{character.Name} did the most damage to {actor.Name} and takes the kill and its loot.", 8));
        EventCreatureDefeated(character, actor);
        AnnounceWardenDefeat(character, actor);
        // Last, so a kill that meets a world objective is not itself paid at the reward it starts (WorldObjectives.cs).
        RecordObjectiveKill(character, actor);
        _characters.Save();
    }

    /// <summary>A creature's death itself (also one nobody can claim: an effect whose caster has gone).</summary>
    private void CreatureDies(WorldActor actor)
    {
        actor.Health = 0;
        SyncTargetGlow(actor);
        actor.Mode = DeadMode; actor.FleeUntil = 0;
        // It drops where it stands: the 2002 death motion, then the dead mode its corpse keeps until it respawns.
        Broadcast(actor, Behavior(actor.Id, actor.Instance, ++actor.VisualStamp, DeathBehavior, DeadMode));
        actor.RespawnAt = Elapsed + (actor.RespawnSeconds > 0 ? actor.RespawnSeconds : actor.WardenOf is null ? 30 : WardenRespawnSeconds);
        actor.Effects.Clear();
        actor.StunnedUntil = 0;
    }

    private void Broadcast(WorldActor actor, INetMessage message)
    {
        foreach (var observer in _clients.Values.Where(c => c.Playing is not null && c.Visible.Contains(actor.Id))) observer.Send(message);
    }

    /// <summary>
    /// A creature's (or an NPC's) move, to everyone who sees it. Each move takes the object's next position stamp: the game applies
    /// a position only when its stamp is newer than the last one it has (the position pack's stamps: position, forced position,
    /// teleport; AC2RE's server takes ++timestamps[POSITION] for every move, as the players' own moves here always did). Until
    /// 0.4.53 a creature's stamp was always 0, so the game showed creatures standing where they appeared while the server walked
    /// them about, and their blows came from where the game did not show them (your "enemies don't seem to run and stalk").
    /// The pack also had 8 bytes too many after its three stamps.
    /// </summary>
    private void BroadcastCreaturePosition(WorldActor actor, byte heading)
    {
        if (++actor.PositionStamp == 0) actor.PositionStamp = 1;
        var stamp = actor.PositionStamp;
        var message = new RawMessage(0x10086, OrderingType.UNORDERED, Script2002.Build(data =>
        {
            data.Write(actor.Id); data.Write(actor.Instance); data.Write((ushort)0);
            data.Write(WireTime); data.Write(actor.At.Cell);
            data.Write(actor.At.X); data.Write(actor.At.Y); data.Write(actor.At.Z);
            data.Write(((uint)heading << 24) | 0x007F7F7Fu); data.Write(4u);
            data.Write(stamp); data.Write((ushort)0); data.Write((ushort)0); data.Write((ushort)0);
        }));
        Broadcast(actor, message);
    }

    /// <summary>MODAC2_DIAG_FLANK=1: every melee creature's choice of where it fights from, in the log.</summary>
    private static readonly bool DiagFlank = Environment.GetEnvironmentVariable("MODAC2_DIAG_FLANK") == "1";

    /// <summary>Turns a creature where it stands to face a place (a player it fights, after it stepped aside).</summary>
    private void FaceCreature(WorldActor actor, Placement toward)
    {
        var dx = toward.X - actor.At.X; var dy = toward.Y - actor.At.Y;
        if (OutdoorGrid.IsOutdoor(toward.Cell) && OutdoorGrid.IsOutdoor(actor.At.Cell))
        {
            dx += ((int)(toward.Cell >> 24) - (int)(actor.At.Cell >> 24)) * OutdoorGrid.Block;
            dy += ((int)((toward.Cell >> 16) & 255) - (int)((actor.At.Cell >> 16) & 255)) * OutdoorGrid.Block;
        }
        if (dx * dx + dy * dy < 0.01f) return;
        var heading = CreaturePath.HeadingOf(dx, dy);
        var half = heading * MathF.PI / 255;
        actor.Orientation = [MathF.Cos(half), 0, 0, -MathF.Sin(half)];
        actor.At = actor.At with { Heading = heading };
        BroadcastCreaturePosition(actor, heading);
    }

    /// <summary>
    /// Moves a creature one step towards a place. Outdoors it may cross into other 20 m cells and other landblocks (the real
    /// game reports a player in the cell that contains it, so a chase or the walk home routinely crosses cell lines). Indoors
    /// it can step through a doorway into an adjacent room.
    /// </summary>
    /// <param name="chasing">A chase: in a dungeon a creature follows a player only into rooms it can see from its own
    /// (its room's stab list). The walk home is not held to that, so a creature can always go back the way it came.</param>
    private bool MoveCreature(WorldActor actor, Placement target, float maximumStep, bool chasing = false)
    {
        if (chasing && actor.At.Cell != target.Cell && DungeonCells.SameDungeon(actor.At.Cell, target.Cell) &&
            !_world!.Population.Dungeons.Sees(actor.At.Cell, target.Cell)) return false;
        var population = _world!.Population;
        maximumStep *= SkillEffect.MovementScale(actor.Effects, SkillEffect.Velocity);
        if (maximumStep == 0) return true; // a root holds its feet but does not end its chase or flight
        if (CreaturePath.Step(population.Surfaces, population.Dungeons, actor.At, target, maximumStep, ref actor.DetourSide,
                chasing ? actor.Chase : null) is not { } step)
            return false;
        var heading = step.Heading;
        actor.At = step.At;
        var half = heading * MathF.PI / 255;
        actor.Orientation = [MathF.Cos(half), 0, 0, -MathF.Sin(half)];
        BroadcastCreaturePosition(actor, heading);
        return true;
    }

    /// <summary>
    /// A death, whatever caused it: the death animation and state, the game's death notice and interface lock, and the
    /// loss of vitae (see <see cref="Vitae"/>; the maximum health and vigor stats the game shows drop with it).
    /// </summary>
    private void KillPlayer(Connection client, SavedCharacter character, string killer, bool vitae = true)
    {
        character.Health = 0;
        client.ArmedSalvagingKit = 0;
        client.SalvageConfirm = 0;
        var protectedDeath = DropDeathEquipment(client, character);
        client.Effects.Clear();
        SyncPlayerMovement(client, character);
        client.StunnedUntil = client.StunImmuneUntil = 0;
        PlayerDied(client);
        StopGathering(client, notify: false);
        client.Send(Script2002.Chat("You have died. Use Resurrect to return to your lifestone."));
        client.Send(new RawMessage(0x1006B, OrderingType.PRIVATE_ORDERED,
            Script2002.Build(data => { data.Write(0x117u); data.Write(1u); })));
        AnnounceDeath(client, $"You were defeated by {killer}.");
        if (!vitae || protectedDeath)
        {
            // Kingsland's rule: a death at another player's hands costs no vitae.
            if (!protectedDeath) client.Send(Script2002.Chat("A death at another player's hands costs no vitae.", 8));
            Script2002.SendVitals(client, character);
            _characters.Save();
            Log.Info($"{character.Name} was defeated by {killer} (no vitae lost).");
            return;
        }
        var before = character.VitaePenalty;
        character.VitaePenalty = Vitae.AfterDeath(before);
        character.VitaeProgress = 0;
        client.Send(Script2002.Chat(character.VitaePenalty > before
            ? $"You have lost {character.VitaePenalty - before} vitae. Your Vitae is at {Vitae.Percent(character.VitaePenalty)}."
            : $"Your Vitae is at {Vitae.Percent(character.VitaePenalty)}, as low as it goes.", 8));
        Script2002.SendVitals(client, character);
        _characters.Save();
        Log.Info($"{character.Name} was defeated by {killer}. Vitae {Vitae.Percent(character.VitaePenalty)}.");
    }

    /// <summary>A critical hit? (<c>@crit</c> can force the answer, with --dev, for testing.)</summary>
    private bool RollCritical(bool criticalSkill, double bonus = 0) =>
        _forcedCritical ?? CriticalHits.Roll(CriticalHits.ChanceFor(criticalSkill) + bonus, Random.Shared);

    private bool? _forcedCritical;

    /// <summary>The nearest player this idle creature would start a fight with, if any.</summary>
    private SavedCharacter? FindPrey(WorldActor creature)
    {
        if (creature.Perception <= 0) return null;
        SavedCharacter? best = null; var bestDistance = float.PositiveInfinity;
        foreach (var client in _clients.Values)
        {
            if (!client.SceneReady || client.Playing is not { } player || Elapsed < client.ProtectedUntil) continue;
            var distance = WorldPopulation.Distance(Position(player), creature.At);
            if (distance >= bestDistance || !CreatureAggression.WouldAttack(creature, player, distance)) continue;
            // It notices only someone it can reach and see: not through a wall between the landscape and a room, not in a room
            // it cannot see from its own, and outdoors not through a building, wall or rock.
            if (!CreatureAggression.Reachable(creature.At.Cell, Position(player).Cell, _world!.Population.Dungeons.Sees) ||
                !_world.Population.Surfaces.CreatureSight(creature.At, Position(player))) continue;
            best = player; bestDistance = distance;
        }
        return best;
    }

    private void TickGameplay(float elapsed)
    {
        if (_world is null) return;
        if (elapsed >= _nextQuestExpiry)
        {
            _nextQuestExpiry = elapsed + 5;
            foreach (var c in _clients.Values.Where(c => c.SceneReady && c.Playing is not null))
                ExpireQuests(c, c.Playing!, DateTimeOffset.UtcNow);
        }
        TickProfile.Lap("quests");
        foreach (var client in _clients.Values.Where(c => c.Playing is not null && c.SceneReady).ToList())
        {
            // A log-off whose animation has played (GameServer.FinishExit).
            if (client.ExitAt > 0)
            {
                if (elapsed >= client.ExitAt) FinishExit(client);
                continue;
            }
            if (client.LootDestroyAt.Count > 0) TickTakenLoot(client, elapsed); // taken corpse items, a few seconds on (LootGameplay)
            if (client.UsedItemDestroyAt.Count > 0) TickUsedItems(client, elapsed); // used-up pack items, a moment on (PackRefresh.cs)
            // Inventory initialization and level rewards also replace the repository; restore live UI/recharge metadata.
            TickMusic(client);
            if (client.Playing!.SkillDisplayNeedsRefresh) SendSkills(client);
            TickProfile.Lap("music and skills");
            if (elapsed >= client.NextScene) { RefreshScene(client); TickProfile.Lap("scenes"); }
            TickCraftKnowledge(client, elapsed);
            if (client.Warmups.Count > 0) { TickWarmups(client, elapsed); TickProfile.Lap("warm-ups"); }
            if (client.Attacking && elapsed >= client.NextAttack) { Attack(client); TickProfile.Lap("attacks"); }
            if (client.ExperienceAgainAt > 0 && elapsed >= client.ExperienceAgainAt)
            {
                client.ExperienceAgainAt = 0;
                Script2002.SendExperience(client, client.Playing!);
            }
        }
        var gone = new List<ulong>();
        // Death can add a recoverable corpse; enumerate this tick's creatures independently
        // of those population changes, so a lethal creature blow cannot terminate the world loop.
        foreach (var actor in _world.Population.Actors.Values.Where(a => a.IsCreature).ToArray())
        {
            if (actor.Health == 0)
            {
                if (elapsed >= actor.RespawnAt)
                {
                    // Not while a game still has an item taken from its corpse a moment ago (LootGameplay.TakenLootSeconds, build 220).
                    if (TakenLootDue(actor.Id) is var due && due > elapsed) { actor.RespawnAt = due; continue; }
                    // A world event's creature does not come back: its corpse goes, and so does it (after this loop).
                    if (actor.Temporary) { gone.Add(actor.Id); continue; }
                    // Its loot window and items go before the corpse itself (an open window on a destroyed corpse crashed the
                    // 2002 game; Connection.OpenLoot also closes any other window still open on it).
                    RemoveCorpseLoot(actor.Id);
                    foreach (var observer in _clients.Values.Where(c => c.Visible.Contains(actor.Id)))
                        observer.Send(DestroyObject(actor.Id));
                    actor.Health = actor.Maximum; actor.Attacker = 0; actor.At = actor.SpawnAt; actor.DamageBy.Clear();
                    actor.Fled = false; actor.FleeUntil = 0; actor.LostSince = 0; actor.LastSeenAt = null; actor.RecoverAt = 0;
                    actor.Mode = PeaceMode; actor.VisualStamp = 0; actor.PositionStamp = 0;
                    actor.Effects.Clear(); actor.StunnedUntil = 0; actor.Chase = new();
                    actor.Instance++;
                    if (actor.Instance == 0) actor.Instance = 1;
                    foreach (var observer in _clients.Values.Where(c => c.Visible.Contains(actor.Id)))
                    {
                        observer.Send(actor.Create(_world.Population.TargetGlowEffect));
                        observer.Send(new RawMessage(0x1006A, OrderingType.VISUAL_ORDERED, Script2002.Build(data =>
                        { data.Write(actor.Id); data.Write(actor.Instance); data.Write((ushort)0); data.Write(0x102u); data.Write(actor.Health); })));
                    }
                    if (_clients.Values.Any(c => c.Target == actor.Id && c.Visible.Contains(actor.Id))) SyncTargetGlow(actor);
                }
                continue;
            }
            // A stunned creature neither moves nor attacks.
            if (elapsed < actor.StunnedUntil) continue;
            if (actor.Attacker == 0)
            {
                if (elapsed < actor.NextAttack) continue;
                if (elapsed >= actor.NextAggroCheck)
                {
                    actor.NextAggroCheck = elapsed + CreatureAggression.LookEvery;
                    if (FindPrey(actor) is { } prey)
                    {
                        // Hostile on sight, at any level: it turns on them, angry (Provoke).
                        Provoke(actor, prey.Id); actor.NextAttack = elapsed + 1;
                        Log.Trace($"{actor.Name} (level {actor.Level}) notices {prey.Name} and attacks.");
                        continue;
                    }
                }
                // Home may be in another cell than where the chase ended (outdoors, routinely).
                if (WorldPopulation.Distance(actor.At, actor.SpawnAt) > 0.5f &&
                    MoveCreature(actor, actor.SpawnAt, CreatureAggression.HomeStep)) actor.NextAttack = elapsed + 0.5f;
                if (CreatureAggression.AtHome(actor) && elapsed >= actor.RecoverAt &&
                    (actor.Health != actor.Maximum || actor.Effects.Count > 0 || actor.Mode != PeaceMode || actor.Fled))
                {
                    actor.Health = actor.Maximum; actor.Effects.Clear(); actor.StunnedUntil = 0; actor.DamageBy.Clear(); actor.Fled = false; actor.Severed.Clear();
                    SendCreatureHealth(actor);
                    actor.Mode = PeaceMode;
                    Broadcast(actor, new RawMessage(0x10082, OrderingType.VISUAL_ORDERED, Script2002.Build(w =>
                    { w.Write(actor.Id); w.Write(actor.Instance); w.Write(++actor.VisualStamp); w.Write(actor.Mode); })));
                }
                continue;
            }
            if (elapsed < actor.NextAttack) continue;
            var target = _clients.Values.FirstOrDefault(c => c.Playing?.Id == actor.Attacker && c.SceneReady);
            if (target?.Playing is not { } character || character.Health == 0)
            { GiveUp(actor, elapsed); continue; }
            var at = Position(character);
            var distance = WorldPopulation.Distance(at, actor.At);
            // Its prey went where it cannot follow (a room it cannot see, the other side of the wall between the landscape and a
            // room), or led it further from home than it hunts anyone: the hunt is over.
            if (CreatureAggression.BeyondStalk(actor) || !CreatureAggression.Reachable(actor.At.Cell, at.Cell, _world.Population.Dungeons.Sees))
            { GiveUp(actor, elapsed); continue; }
            // Low on health it turns and flees, once a life; when the flight is over, it fights to the death an attacker who
            // kept after it, and retreats home from one who let it go (CreatureAggression).
            if (actor.FleeUntil > 0)
            {
                if (elapsed < actor.FleeUntil)
                {
                    if (MoveCreature(actor, CreatureAggression.AwayFrom(actor.At, at, 30f), CreatureAggression.FleeStep))
                    { actor.NextAttack = elapsed + 0.5f; continue; }
                    // Cornered: it can flee no further.
                }
                actor.FleeUntil = 0;
                if (distance > CreatureAggression.FleeFollow)
                {
                    // It retreats home, wounded: it recovers only once left alone there (RecoverSeconds).
                    target.Send(Script2002.Chat($"{actor.Name} retreats.", 2));
                    GiveUp(actor, elapsed); actor.RecoverAt = elapsed + CreatureAggression.RecoverSeconds; continue;
                }
                target.Send(Script2002.Chat($"{actor.Name} turns at bay!", 2));
            }
            else if (CreatureAggression.ShouldFlee(actor))
            {
                actor.Fled = true; actor.FleeUntil = elapsed + CreatureAggression.FleeSeconds;
                target.Send(Script2002.Chat($"{actor.Name} turns and flees!", 2));
                MoveCreature(actor, CreatureAggression.AwayFrom(actor.At, at, 30f), CreatureAggression.FleeStep);
                actor.NextAttack = elapsed + 0.5f;
                continue;
            }
            // It stalks its prey: in sight (within StalkSight; walls, buildings and rocks block it outdoors) it follows them; out
            // of sight it goes where it last saw them and gives up once it has lost them for LoseTrackSeconds.
            if (distance <= CreatureAggression.StalkSight && _world.Population.Surfaces.CreatureSight(actor.At, at))
            { actor.LostSince = 0; actor.LastSeenAt = at; }
            else
            {
                if (actor.LostSince == 0) actor.LostSince = elapsed;
                if (elapsed - actor.LostSince >= CreatureAggression.LoseTrackSeconds) { GiveUp(actor, elapsed); continue; }
                if (actor.LastSeenAt is { } last && WorldPopulation.Distance(actor.At, last) > 1f)
                    MoveCreature(actor, last, CreatureAggression.ChaseStep, chasing: true);
                actor.NextAttack = elapsed + 0.5f;
                continue;
            }
            // No blows while the player is arriving (a login, a recall, a portal: the scene is drawn, then a short grace). The
            // creature holds its blow but stays in the fight, so it does not go home and heal; a player who attacks gives
            // the grace up at once (Attack).
            if (elapsed < target.ProtectedUntil) { actor.NextAttack = elapsed + 1; continue; }
            // A caster (CreatureRoles) keeps its distance and attacks from up to its range; others come to arm's length.
            var role = CreatureRoles.Of(actor);
            var reach = role?.Range ?? CreatureRoles.MeleeReach;
            // A melee creature comes to the distance that suits its size (CreatureAggression.StandOff, build 236), so the game's
            // camera shows it in front of the player rather than hidden behind the player's body; a caster stops at its range.
            var standOff = role is null ? CreatureAggression.StandOff(_world.Population.Surfaces.BodyRadius(actor.Visual) * actor.Scale) : reach - 0.5f;
            if (distance > reach)
            {
                // Out of reach: it closes in at its stride (CreatureAggression.ChaseStep), round what stands in its way; with
                // nowhere to step (cornered, or a room of its dungeon it cannot see) it gives up.
                if (!MoveCreature(actor, at, Math.Min(CreatureAggression.ChaseStep, distance - standOff), chasing: true))
                { GiveUp(actor, elapsed); continue; }
                actor.NextAttack = elapsed + 0.5f;
                continue;
            }
            // Within reach but not where it fights from (its distance, and to one side of the way the player faces, where the camera
            // shows it: CreatureAggression.FightingSpot): a step there, turned to face its prey, and the blow goes on regardless.
            var fightSpot = role is null ? CreatureAggression.FightingSpot(at, actor.At, standOff) : null;
            var stepped = fightSpot is { } spot && WorldPopulation.Distance(actor.At, spot) is var off and > 0.3f && float.IsFinite(off) &&
                MoveCreature(actor, spot, Math.Min(CreatureAggression.ChaseStep, off), chasing: true);
            if (stepped) FaceCreature(actor, at);
            if (DiagFlank) Log.Info($"Flank: {actor.Name} {distance:0.0} m from {character.Name} (facing {at.Heading}, stand-off {standOff:0.0}): " +
                $"{(role is not null ? "a caster" : fightSpot is null ? "stands well" : stepped ? $"stepped towards {WorldPopulation.Distance(at, actor.At):0.0} m" : "could not step")}.");
            // A blow every 2 seconds, slower under Leaden Weapon (Weapon_Speed, build 172).
            actor.NextAttack = elapsed + 2 * (float)SkillEffect.Factor(actor.Effects, SkillEffect.WeaponSpeed);
            var lands = CombatRules.CreatureHits(actor, character);
            // A melee blow that would land can be blocked with a shield or parried (and countered) with a melee weapon
            // (CombatDefence.cs); spells cannot. Decided before the blow is shown, so the game is told how it ended.
            var defence = lands && role is null ? RollDefence(character) : Defence.None;
            var critical = lands && defence == Defence.None && RollCritical(false);
            var result = !lands ? MissResult : defence != Defence.None ? EvadeResult : critical ? CriticalResult : HitResult;
            // A blow that lands is worked out before it is shown, so its story can carry the number (0.4.67).
            uint blow = 0, absorbed = 0;
            if (lands && defence == Defence.None)
            {
                var balanced = EffectDamage(actor.Effects, BalancedCreatureDamage(actor.Damage));
                var full = critical ? CriticalHits.Damage(balanced) : balanced;
                // Kingsland's armour rule: what the character wears on the body takes part of the blow (a role's share of it).
                var armour = role is null ? ArmourOf(character) : (int)Math.Round(ArmourOf(character) * role.Armour);
                var reduced = ArmourRule.Reduce(full, armour);
                // The blow after armour on Kingsland's curve at the creature's level, in whole points (KingslandScale), and what
                // the armour took of it (at least 1 when it took any).
                var dealt = KingslandScale.Damage(reduced, actor.Level);
                absorbed = reduced < full ? KingslandScale.Whole(KingslandScale.Damage(full - reduced, actor.Level)) : 0;
                blow = KingslandScale.Points(character.Health, dealt);
            }
            // A melee creature swings, a caster casts: with the result, the game draws the flinch, the evade of a missed, blocked or
            // parried blow, or the spell's effects (CreatureSwing, CreatureCast). The story carries the blow's number where it can,
            // so the game's own line tells it ("hits you with Melee Auto Attack for N points of damage", not 0) and floats it once.
            var change = -KingslandScale.Floating(blow);
            var carried = role is null ? CreatureSwing(actor, character.Id, result, change) : CreatureCast(actor, character.Id, role.SkillId, result, change);
            if (!lands)
            {
                target.Send(Script2002.Chat(role is null ? $"{actor.Name} misses you." : $"{actor.Name}{role.Miss}.", 2));
                continue;
            }
            if (Defended(target, character, actor, defence) is { } defended)
            {
                target.Send(Script2002.Chat(defended, 2));
                if (actor.Health == 0) actor.Attacker = 0;
                continue;
            }
            if (!carried) ShowPlayerDamage(target, actor.Id, change);
            // On a development world every blow is written down (the real-game check compares it with what the game shows, 0.4.67).
            if (_devCommands) Log.Info($"Blow: {actor.Name} hits {character.Name} for {blow} ({(critical ? "critical, " : "")}armour took {absorbed}{(carried ? ", told by the story" : "")}); health {character.Health} -> {character.Health - blow} of {character.HealthCap}.");
            character.Health -= blow;
            var hit = role is null
                ? (critical ? $"{actor.Name} critically hits you for {KingslandScale.Shown(blow)} damage!" : $"{actor.Name} hits you for {KingslandScale.Shown(blow)} damage.")
                : $"{actor.Name} {role.Hit}{(critical ? ", critically," : "")} for {KingslandScale.Shown(blow)} damage{(critical ? "!" : ".")}";
            target.Send(Script2002.Chat(hit + (absorbed > 0 ? $" Your armour took {absorbed:#,0}." : ""), 2));
            Script2002.SendVitals(target, character);
            _positionsChanged = true;
            if (character.Health == 0)
            {
                actor.Attacker = 0;
                KillPlayer(target, character, actor.Name);
            }
            else if (role is not null) AfflictPlayer(actor, target, character, role); // a spell's burning, stun or curse (CreatureAfflictions.cs)
        }
        TickProfile.Lap("creatures");
        foreach (var id in gone) RemoveEventCreature(id);
        TickEmptyCorpses(elapsed); TickProfile.Lap("corpses");
        TickEffects(elapsed); TickProfile.Lap("effects");
        RefreshFellowships(elapsed);
        TickDuels();
        TickWalks(elapsed); // a development world's walks (WalkGameplay.cs)
        TickEscorts(elapsed); TickProfile.Lap("fellows, duels, escorts");
        TickTerritories(elapsed); TickProfile.Lap("territories");
        TickKingdoms(elapsed); // the holders' Kingdom Points, the oubliettes (KingdomGameplay.cs)
        TickWorldEvents(elapsed); TickProfile.Lap("world events");
        TickLiveWorld(elapsed); TickProfile.Lap("live world");
        TickTeleportOrders(elapsed); // a place chosen in the host's Teleport window (TeleportGameplay.cs)
        TickShopWindows(); // a shop window whose buyer walked away closes (ShopWindowGameplay.cs)
        TickBenchWindows(); // so does a crafting bench whose crafter left its forge (CraftBenchWindow.cs)
        TickCelebrations(); // a level's sparkles' end (CelebrationGameplay.cs)
        TickTrades(); // a trade whose two have parted, died or left ends (TradeGameplay.cs)
        TickMining(); // a finished swing at a mining stone gives its minerals (MiningGameplay.cs)
        TickChopping(); // and a finished chop its wood (GatheringGameplay.cs)
        TickTitlePages(elapsed); // logins whose title page has shown long enough get their character list (GameServer.TitleSeconds)
        TickProfile.Lap("teleports, shards");
        if (elapsed >= _nextRegeneration)
        {
            _nextRegeneration = elapsed + 2;
            foreach (var client in _clients.Values.Where(c => c.SceneReady && c.Playing is { Health: > 0 }))
            {
                var character = client.Playing!;
                var inCombat = client.Attacking || _world.Population.Actors.Values.Any(a => a.IsCreature && a.Health > 0 && a.Attacker == character.Id);
                var health = character.Health; var vigor = character.Vigor;
                // The game's own regeneration (5 vigor, 2 health a tick) on Kingsland's curve at the character's level, the
                // fractions carried to the next tick: a rest takes as long as it always did, at every level.
                var vigorBack = Math.Max(0, SkillEffect.Modify(character.Effects, inCombat ? 0x3010Cu : 0x30107u, 5));
                character.Vigor = Math.Min(character.VigorCap, character.Vigor + KingslandScale.RegainVigor(ref client.VigorCarry, vigorBack));
                // A Game Master's health comes back as many times faster as it is larger, so a rest takes as long as anyone's.
                var regained = Math.Max(0, SkillEffect.Modify(character.Effects, 0x30106, 2)) * (character.GameMaster ? GameMasterRules.HealthFactor : 1);
                if (!inCombat)
                    character.Health = Math.Min(character.HealthCap, character.Health + KingslandScale.Regain(ref client.HealthCarry, regained, character.Level));
                TickMeal(client, character, inCombat);
                if (health != character.Health || vigor != character.Vigor) { Script2002.SendVitals(client, character); _positionsChanged = true; }
            }
            TickProfile.Lap("regeneration");
        }
    }
}
