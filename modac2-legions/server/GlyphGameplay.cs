namespace MODAC2.Server;

/// <summary>
/// Vault glyphs in play (see <see cref="VaultGlyphs"/>): a hoarding creature's corpse now and then holds the glyph of its vault;
/// a vault's surface entrance opens for that glyph and keeps it; <c>@glyphs [WORD]</c> says which glyphs you carry,
/// which vault each opens and who carries them. With --dev, <c>@glyph NAME</c> gives one and <c>@glyphs always</c> makes every
/// hoarding creature drop its glyph (for testing).
/// </summary>
internal sealed partial class GameServer
{
    private bool _alwaysDropGlyphs;

    /// <summary>Now and then a hoarding creature's glyph lies on its corpse, for its killer. True when it dropped one.</summary>
    private bool DropGlyph(WorldActor actor, SavedCharacter owner)
    {
        if (_world?.Population.Glyphs is not { Template: not null } glyphs || actor.Glyph is not { } name || glyphs.ByGlyph(name) is not { } vault)
            return false;
        if (_corpseLoot.Count >= 4096 || Random.Shared.NextDouble() >= (_alwaysDropGlyphs ? 1 : glyphs.DropChance)) return false;
        var item = glyphs.Make(vault, 0x8191000000000000UL | (++_nextCorpseItem & 0x0000FFFFFFFFFFFFUL));
        if (_corpseLoot.TryGetValue(actor.Id, out var pending) && pending.Owner == owner.Id) pending.Items.Add(item);
        else _corpseLoot[actor.Id] = new PendingCorpseLoot(owner.Id, [item]);
        Log.Info($"{owner.Name} found {vault.Glyph} on {actor.Name}'s corpse.");
        return true;
    }

    /// <summary>
    /// A vault's portal: true when the traveller may go through. It opens for the vault's glyph, which it keeps; without one it
    /// says what is needed and who carries it.
    /// </summary>
    private bool OpenVault(Connection client, SavedCharacter character, WorldActor portal)
    {
        if (portal.RequiredGlyph is not { } wanted) return true;
        var glyph = character.Items.FirstOrDefault(i => i.Equipped == 0 && VaultGlyphs.IsGlyph(i) && i.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase));
        var vault = _world?.Population.Glyphs.ByGlyph(wanted);
        var place = vault?.Dungeon?.Name ?? "the vault";
        if (glyph is null)
        {
            client.Send(Script2002.Chat($"The portal to {place} is sealed. It opens only for {VaultGlyphs.WithArticle(wanted)}{Carriers(vault)}", 8));
            return false;
        }
        character.Items.Remove(glyph);
        _characters.Save();
        client.Send(DestroyObject(glyph.Id, glyph.InstanceFor(character)));
        RefreshPack(client, character); // only the pack changed: its contents list, not the whole session start (that crashed the Legions game at +0x30A3F on its next scene, build 239)
        client.Send(Script2002.Chat($"The portal takes your {wanted} and opens to {place}.", 8));
        Log.Info($"{character.Name} opened {place} with {wanted}.");
        RecordVaultOpened(client, character, wanted); // a retail shard quest for this vault (RetailQuestGameplay.cs)
        return true;
    }

    /// <summary>"; Banderling Ravers and Banderling Thrashers carry them." (the most numerous three), or ".".</summary>
    private static string Carriers(VaultGlyphs.Vault? vault)
    {
        var kinds = vault?.Hoarders.OrderByDescending(p => p.Value).ThenBy(p => p.Key).Take(3).Select(p => WorldEventsContent.Plural(p.Key)).ToList() ?? [];
        return kinds.Count == 0 ? "." : $"; {string.Join(kinds.Count == 2 ? " and " : ", ", kinds)} carry them.";
    }

    private bool HandleGlyphCommand(Connection client, string text)
    {
        var words = text.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0 || client.Playing is not { } character || _world is null) return false;
        var glyphs = _world.Population.Glyphs;
        if (words[0].Equals("@glyph", StringComparison.OrdinalIgnoreCase) && DevFor(client))
        {
            // @glyph NAME (development aid): a glyph into the pack.
            var vault = words.Length > 1 ? glyphs.Find(words[1]).FirstOrDefault() : null;
            if (vault is null || glyphs.Template is null) { client.Send(Script2002.Chat("Use @glyph and a vault's name, e.g. @glyph Oriad.")); return true; }
            if (character.Items.Count(i => i.Equipped == 0) >= Backpack.Capacity) { client.Send(Script2002.Chat("Your backpack is full.")); return true; }
            var item = glyphs.Make(vault, NextCharacterItemId(character));
            item.TakeDefinitionFrom(glyphs.Template);
            character.Items.Add(item);
            _characters.Save();
            client.Send(Script2002.Item(character, item));
            RefreshPack(client, character); // only the pack changed: its contents list, not the whole session start (that crashed the Legions game at +0x30A3F on its next scene, build 239)
            client.Send(Script2002.Chat($"You are given {VaultGlyphs.WithArticle(vault.Glyph)} (development aid).", 8));
            return true;
        }
        if (!words[0].Equals("@glyphs", StringComparison.OrdinalIgnoreCase)) return false;
        if (words.Length > 1 && words[1].Equals("always", StringComparison.OrdinalIgnoreCase) && DevFor(client))
        {
            _alwaysDropGlyphs = !_alwaysDropGlyphs;
            client.Send(Script2002.Chat(_alwaysDropGlyphs ? "Every hoarding creature now drops its glyph (development aid)." : "Glyphs drop now and then again.", 8));
            return true;
        }
        if (glyphs.Vaults.Count == 0 || glyphs.Template is null) { client.Send(Script2002.Chat("This world has no vault glyphs.")); return true; }
        var carried = character.Items.Where(i => i.Equipped == 0 && VaultGlyphs.IsGlyph(i)).GroupBy(i => i.Name).Select(g => g.Count() > 1 ? $"{g.Key} x{g.Count()}" : g.Key).ToList();
        if (words.Length == 1)
        {
            client.Send(Script2002.Chat(carried.Count == 0 ? "You carry no glyphs." : $"Your glyphs: {string.Join(", ", carried)}.", 8));
            var open = glyphs.Vaults.Where(v => v.Dungeon is not null).ToList();
            client.Send(Script2002.Chat($"{open.Count} vault entrances open for their glyph: {string.Join(", ", open.Select(v => v.Key))}. " +
                                        "Their glyphs drop from the creatures that hoard them; @glyphs NAME says which.", 8));
            return true;
        }
        var found = glyphs.Find(words[1]).ToList();
        if (found.Count == 0) { client.Send(Script2002.Chat($"No vault matches \"{words[1]}\".")); return true; }
        foreach (var vault in found.Take(6))
            client.Send(Script2002.Chat(vault.Dungeon is { } dungeon
                ? $"{vault.Glyph}: opens {vault.PortalName} at cell 0x{vault.Entrance!.At.Cell:X8}, leading to {dungeon.Name}" +
                  (vault.AuthoredRoute ? " (Kingsland route; original destination unavailable)" : "") + Carriers(vault)
                : $"{vault.Glyph}: its vault ({vault.PortalName}) is not in this world{Carriers(vault)}", 8));
        return true;
    }
}
