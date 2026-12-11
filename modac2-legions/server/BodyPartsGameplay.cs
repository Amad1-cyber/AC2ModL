// SPDX-License-Identifier: AGPL-3.0-only
using System.Text.RegularExpressions;

namespace MODAC2.Server;

/// <summary>
/// Heads and body parts of humanoid enemies (0.4.73, your "add trophies to each enemy, a head of the dead, their head is off and
/// enable to pick it for exp turn in, add cut body parts, abdomen, arms, legs, hands, of the enemy ... they drop these body parts when
/// they are hit hard enough of all enemies that are humanoid", "enable to sell all those parts" and "or cook them"):
/// <list type="bullet">
/// <item>every humanoid enemy killed leaves its head in its corpse ("Drudge Outcast's Head"), which a townsperson who gives hunts
/// takes for half the kill's experience (double-clicked, or <c>@bounty</c> beside one);</item>
/// <item>a hard blow (a critical, or one taking a fifth of its health or more) cuts off an arm, a leg, a hand or the abdomen, at most
/// <see cref="MostParts"/> of a creature, which lie in its corpse with its loot;</item>
/// <item>heads, parts and creature trophies are sold to any vendor (<c>@sell parts</c> with its shop open, or each dragged onto the
/// money bag), and an arm, leg, hand or abdomen roasts into Roasted Meat that feeds (<c>@cook</c>, out of a fight).</item>
/// </list>
/// The 2002 game cannot draw a body without its head, so the head is an item only. Each part is drawn as a creature part the game's
/// loot windows already show (the Burun Slavetaker's Head, a Gigurath Claw, a Grutt Leg, Moarsman Claws, a Mimbu Carapace; item class
/// 0x81, as every trophy).
/// </summary>
internal sealed partial class GameServer
{
    internal const int MostParts = 3;
    internal const double HardBlowShare = 0.2;

    /// <summary>The parts and the creature part each is drawn as.</summary>
    private static readonly (string Part, uint Entity)[] BodyParts =
        [("Arm", 0x47000F70), ("Leg", 0x47000F6D), ("Hand", 0x47000F68), ("Abdomen", 0x47000F69)];
    private const uint HeadEntity = 0x4700109D; // Burun Slavetaker's Head

    /// <summary>The enemies that stand like people, by their names (the 2002 data keeps no body plan a server can read).</summary>
    private static readonly Regex Humanoid = new(
        @"\b(Drudges?|Burun|Banderlings?|Sclavus|Crones?|Hags?|Revenants?|Knights?|Lugians?|Tumeroks?|Humans?|Bandits?|Raiders?|Slavetakers?|Slavers?|" +
        @"Kidnappers?|Mosswarts?|Moarsm[ae]n|Monouga|Mimbu|Skeletons?|Zombies?|Spectres?|Specters?|Wraiths?|Ghosts?|Liches?|Warlocks?|Shamans?|Mystics?|" +
        @"Druids?|Sorcer(?:er|ess)|Witch(?:es)?|Cultists?|Brigands?|Thugs?|Rogues?|Assassins?|Chieftains?|Warriors?|Soldiers?|Guards?|Captains?|" +
        @"Legionar(?:y|ies)|Conscripts?|Prefects?|Outcasts?)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static bool IsHumanoid(WorldActor actor) => actor.IsCreature && Humanoid.IsMatch(actor.Name);

    /// <summary>A blow that landed: a hard one on a humanoid enemy cuts something off (kept with it until it dies or comes back).</summary>
    private void MaybeSever(WorldActor actor, uint damage, bool critical)
    {
        if (!IsHumanoid(actor) || actor.Severed.Count >= MostParts || !(critical || damage >= actor.Maximum * HardBlowShare)) return;
        var free = BodyParts.Select(p => p.Part).Where(p => actor.Severed.Count(s => s == p) < (p == "Abdomen" ? 1 : 2)).ToList();
        if (free.Count > 0) actor.Severed.Add(free[Random.Shared.Next(free.Count)]);
    }

    /// <summary>Its head (a humanoid's), then the parts it lost, for its corpse.</summary>
    private IEnumerable<SavedItem> HeadAndParts(WorldActor actor)
    {
        if (!IsHumanoid(actor) || _world is null) { actor.Severed.Clear(); yield break; }
        var templates = _world.Population.ItemTemplates;
        if (templates.TryGetValue(HeadEntity, out var head))
            yield return PartItem(head, $"{actor.Name}'s Head", actor, bounty: Math.Max(1, actor.Xp / 2));
        foreach (var part in actor.Severed.ToList())
            if (BodyParts.FirstOrDefault(p => p.Part == part) is { Entity: not 0 } kind && templates.TryGetValue(kind.Entity, out var look))
                yield return PartItem(look, $"{actor.Name}'s {part}", actor, bounty: 0);
        actor.Severed.Clear();
    }

    private SavedItem PartItem(SavedItem look, string name, WorldActor actor, uint bounty)
    {
        var item = CorpseItem(look, 0);
        item.Name = name; item.Authored = true; item.NativeName = null;
        item.PartLevel = Math.Max(1, actor.Level); item.BountyXp = bounty;
        item.Text = bounty > 0 ? $"Taken from a level {actor.Level} {actor.Name}. A townsperson who gives hunts pays {bounty:#,0} experience for it."
                               : $"Cut from a level {actor.Level} {actor.Name}. Sell it, or roast it (@cook).";
        return item;
    }

    internal static bool IsHead(SavedItem item) => item.PartLevel > 0 && item.Name.EndsWith("'s Head", StringComparison.Ordinal);
    internal static bool IsCookable(SavedItem item) => item.PartLevel > 0 && !IsHead(item) || item.Authored && item.Name == RawMeat;

    /// <summary>What a vendor pays for a head, a part or a trophy, or 0 when it is none of them.</summary>
    private uint PartPrice(SavedItem item) =>
        IsHead(item) ? 2 + item.PartLevel / 3 : item.PartLevel > 0 ? 1 + item.PartLevel / 5 : Trophies.ContainsKey(item.Entity) ? 3u : 0u;

    /// <summary>The heads carried, handed to a townsperson who gives hunts, for their experience. True when any were taken.</summary>
    private bool TurnInHeads(Connection client, SavedCharacter character, WorldActor giver)
    {
        var heads = character.Items.Where(i => i.Equipped == 0 && IsHead(i)).ToList();
        if (heads.Count == 0) return false;
        var total = 0UL;
        foreach (var head in heads)
        {
            character.Items.Remove(head);
            client.Send(Script2002.ItemRemoved(head.Id));
            client.Send(DestroyObject(head.Id, head.InstanceFor(character)));
            total += head.BountyXp * (ulong)Math.Max(1, head.Quantity);
        }
        RefreshPack(client, character); // only the pack changed: its contents list, not the whole session start (that crashed the Legions game at +0x30A3F on its next scene, build 239)
        var given = AwardExperience(client, character, (uint)Math.Min(uint.MaxValue, total));
        _characters.Save();
        client.Send(Script2002.Chat($"{giver.Name} takes {(heads.Count == 1 ? heads[0].Name : $"{heads.Count} heads")} and pays you {given:#,0} experience.", 8));
        Log.Info($"{character.Name} turned in {heads.Count} head(s) to {giver.Name} for {given} experience.");
        return true;
    }

    private bool HandleBodyPartsCommand(Connection client, string text)
    {
        var command = text.Trim();
        if (client.Playing is not { } character) return false;
        if (command.Equals("@bounty", StringComparison.OrdinalIgnoreCase))
        {
            var giver = _world?.Population.Actors.Values.Where(a => a.IsNpc && _huntGivers.Contains(WorldPopulation.NpcIdentity(a)) && client.Visible.Contains(a.Id))
                .MinBy(a => WorldPopulation.Distance(Position(character), a.At));
            if (giver is null || WorldPopulation.Distance(Position(character), giver.At) > 5)
            { client.Send(Script2002.Chat("Stand by a townsperson who gives hunts (the Master of the Hunt, Teltawa, Mijeeko and others) to turn in heads.")); return true; }
            if (!TurnInHeads(client, character, giver)) client.Send(Script2002.Chat("You carry no heads. Humanoid enemies leave theirs when they fall.", 8));
            return true;
        }
        if (command.Equals("@sell parts", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryCurrentShop(client, out _, out var merchant))
            { client.Send(Script2002.Chat("Double-click a vendor next to you first, then say @sell parts.")); return true; }
            var sold = character.Items.Where(i => i.Equipped == 0 && !i.Bonded && i.Quest == 0 && PartPrice(i) > 0).ToList();
            if (sold.Count == 0) { client.Send(Script2002.Chat("You carry no heads, body parts or trophies to sell.", 8)); return true; }
            var gold = 0u;
            foreach (var item in sold)
            {
                gold += PartPrice(item) * (uint)Math.Max(1, item.Quantity);
                character.Items.Remove(item);
                client.Send(Script2002.ItemRemoved(item.Id));
                client.Send(DestroyObject(item.Id, item.InstanceFor(character)));
            }
            character.Gold = (uint)Math.Min(uint.MaxValue, (ulong)character.Gold + gold);
            _characters.Save();
            RefreshPack(client, character); // only the pack changed: its contents list, not the whole session start (that crashed the Legions game at +0x30A3F on its next scene, build 239)
            Script2002.SendVitals(client, character); // the gold, as a stat update
            Script2002.SendVitals(client, character);
            client.Send(Script2002.Chat($"{merchant.Name} buys {sold.Count} head(s), part(s) and trophies for {gold} gold.", 8));
            ShopReaction(merchant, bought: false); // the vendor's word and nod (ShopWindowGameplay.cs)
            return true;
        }
        if (command.Equals("@cook", StringComparison.OrdinalIgnoreCase))
        {
            if (InCombat(client, character)) { client.Send(Script2002.Chat("You cannot cook while fighting.")); return true; }
            var raw = character.Items.Where(i => i.Equipped == 0 && IsCookable(i)).ToList();
            if (raw.Count == 0) { client.Send(Script2002.Chat("You have nothing to roast: Raw Meat (@butcher a beast), or an arm, a leg, a hand or an abdomen cut from an enemy.", 8)); return true; }
            var meat = _world!.Population.ItemTemplates.Where(t => t.Key >= ConsumableOfferBase && t.Key < ConsumableOfferBase + 0x100 && t.Value.Name == "Roasted Meat")
                .Select(t => t.Value).FirstOrDefault();
            if (meat is null) { client.Send(Script2002.Chat("Roasting is not set up on this world (content/consumables.json has no Roasted Meat).")); return true; }
            foreach (var part in raw)
            {
                character.Items.Remove(part);
                client.Send(Script2002.ItemRemoved(part.Id));
                client.Send(DestroyObject(part.Id, part.InstanceFor(character)));
                var cooked = new SavedItem { Id = NextCharacterItemId(character), Entity = meat.Entity, Visual = meat.Visual, Implement = meat.Implement,
                    Mask = meat.Mask, Hand = meat.Hand, Name = meat.Name };
                cooked.TakeDefinitionFrom(meat);
                cooked.Authored = true; cooked.Text = meat.Text;
                if (_ownIcons.TryGetValue(cooked.Name, out var icon)) cooked.Icon = icon;
                character.Items.Add(cooked);
                client.Send(Script2002.Item(character, cooked));
            }
            _characters.Save();
            RefreshPack(client, character); // only the pack changed: its contents list, not the whole session start (that crashed the Legions game at +0x30A3F on its next scene, build 239)
            client.Send(Script2002.Chat($"You roast {raw.Count} piece(s) over a small fire: {raw.Count} Roasted Meat.", 8));
            return true;
        }
        return false;
    }
}
