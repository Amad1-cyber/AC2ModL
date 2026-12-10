namespace MODAC2.Server;

/// <summary>
/// Player against player, Kingsland's rule: the world is non-PvP, except for duels both players agree to. <c>@duel NAME</c>
/// challenges a player within <see cref="DuelReach"/> m; the same command back accepts. While the duel lasts each can attack
/// the other (select and attack as against a creature): hits use the same numbers, armour and critical hits as against
/// creatures. Nobody dies in a duel: it ends when one is brought down to 1 health (they yield), after
/// <see cref="DuelSeconds"/> seconds, or when the two are more than <see cref="DuelApart"/> m apart.
/// </summary>
internal sealed partial class GameServer
{
    private const float DuelReach = 20, DuelApart = 60, DuelSeconds = 180, ChallengeSeconds = 60;

    private sealed record Duel(ulong A, ulong B, float EndsAt);

    private readonly List<Duel> _duels = new();
    /// <summary>Open challenges: challenger → (challenged, until).</summary>
    private readonly Dictionary<ulong, (ulong Whom, float Until)> _challenges = new();

    private Duel? DuelOf(ulong character) => _duels.FirstOrDefault(d => d.A == character || d.B == character);

    private bool InDuel(ulong a, ulong b) => _duels.Any(d => d.A == a && d.B == b || d.A == b && d.B == a);

    private bool HandleDuelCommand(Connection client, string text)
    {
        var parts = text.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0 || !parts[0].Equals("@duel", StringComparison.OrdinalIgnoreCase) || client.Playing is not { } character) return false;
        if (parts.Length == 1)
        {
            client.Send(Script2002.Chat(DuelOf(character.Id) is { } current
                ? $"You are duelling {CharacterById(current.A == character.Id ? current.B : current.A)?.Name} for another {Math.Max(0, current.EndsAt - Elapsed):0} s."
                : "Kingsland is peaceful between players except in duels: @duel NAME challenges someone within 20 m; they accept with @duel and your name.", 8));
            return true;
        }
        if (character.Health == 0) { client.Send(Script2002.Chat("You cannot duel while dead.")); return true; }
        if (DuelOf(character.Id) is not null) { client.Send(Script2002.Chat("Finish your duel first.")); return true; }
        if (Near(character, parts[1], DuelReach) is not { Playing: { } other } opponent || other.Health == 0)
        { client.Send(Script2002.Chat($"Nobody of that name stands within {DuelReach:0} m.")); return true; }
        if (DuelOf(other.Id) is not null) { client.Send(Script2002.Chat($"{other.Name} is already duelling.")); return true; }
        // Accepting: the other one challenged this player.
        if (_challenges.TryGetValue(other.Id, out var theirs) && theirs.Whom == character.Id && Elapsed <= theirs.Until)
        {
            _challenges.Remove(other.Id);
            _challenges.Remove(character.Id);
            _duels.Add(new Duel(other.Id, character.Id, Elapsed + DuelSeconds));
            foreach (var (c, foe) in new[] { (client, other), (opponent, character) })
                c.Send(Script2002.Chat($"The duel with {foe.Name} begins! Select them and attack. It ends at 1 health, after {DuelSeconds / 60:0} minutes, or {DuelApart:0} m apart.", 8));
            Log.Info($"Duel: {other.Name} and {character.Name}.");
            return true;
        }
        _challenges[character.Id] = (other.Id, Elapsed + ChallengeSeconds);
        client.Send(Script2002.Chat($"You challenge {other.Name} to a duel.", 8));
        opponent.Send(Script2002.Chat($"{character.Name} challenges you to a duel. Type @duel {character.Name} within a minute to accept.", 8));
        return true;
    }

    /// <summary>An attack on the duel opponent the attacker has selected. True when it was one (whatever it did).</summary>
    private bool TryAttackDuelOpponent(Connection client, SavedCharacter character, uint skill, out bool attacked)
    {
        attacked = false;
        if (DuelOf(character.Id) is not { } duel) return false;
        var foeId = duel.A == character.Id ? duel.B : duel.A;
        if (client.Target != foeId) return false;
        var foeClient = _clients.Values.FirstOrDefault(c => c.Playing?.Id == foeId && c.SceneReady);
        if (foeClient?.Playing is not { } foe || foe.Health <= 1) { EndDuel(duel, null, "the duel is over"); return true; }
        var mode = WeaponMode(character);
        var behavior = skill != 0 && _world?.Population.Skills.TryGetValue(skill, out var active) == true && active.Behavior != 0 ? active.Behavior : BasicBehavior(mode);
        var spell = StoryFor(client, character, skill, mode, ref behavior);
        var range = skill == 0 && spell is not null ? Math.Max(3f, spell.Range)
            : _world?.Population.Skills.TryGetValue(skill, out var definition) == true ? Math.Max(3f, definition.Range) : 3f;
        if (WorldPopulation.Distance(Position(character), Position(foe)) > range)
        { client.Send(Script2002.Chat("Your opponent is out of range.")); client.Attacking = false; return true; }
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
            // After armour, on Kingsland's curve at the striker's level (KingslandScale); a duel never takes the last point.
            var dealt = WeaponBlow(character, ArmourRule.Reduce(full, ArmourOf(foe)), MainHand(character));
            damage = KingslandScale.Points(foe.Health - 1, dealt);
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
        if (skill == 0) StrikeOffhandPlayer(client, character, foeClient, healthFloor: 1);
        if (foe.Health <= 1) EndDuel(duel, character, $"{foe.Name} yields");
        return true;
    }

    private void EndDuel(Duel duel, SavedCharacter? winner, string how)
    {
        _duels.Remove(duel);
        foreach (var id in new[] { duel.A, duel.B })
        {
            var c = _clients.Values.FirstOrDefault(x => x.Playing?.Id == id);
            if (c is null) continue;
            c.Attacking = false;
            c.Send(Script2002.Chat(winner is null ? $"The duel ends: {how}." : $"The duel ends: {how}. {winner.Name} wins.", 8));
        }
        Log.Info($"Duel ended: {how}{(winner is null ? "" : $"; {winner.Name} won")}.");
    }

    /// <summary>Every tick: duels that ran out of time or whose duellists parted or left.</summary>
    private void TickDuels()
    {
        foreach (var duel in _duels.ToList())
        {
            var a = _clients.Values.FirstOrDefault(c => c.Playing?.Id == duel.A && c.SceneReady)?.Playing;
            var b = _clients.Values.FirstOrDefault(c => c.Playing?.Id == duel.B && c.SceneReady)?.Playing;
            if (a is null || b is null) EndDuel(duel, a ?? b, "a duellist left");
            else if (Elapsed >= duel.EndsAt) EndDuel(duel, null, "time is up");
            else if (WorldPopulation.Distance(Position(a), Position(b)) > DuelApart) EndDuel(duel, null, "the duellists parted");
        }
    }
}
