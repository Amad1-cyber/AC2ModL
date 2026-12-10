using System.Text;
using AC2RE.Definitions;

namespace MODAC2.Server;

internal sealed partial class GameServer
{
    private void QueryAllegiance(Connection client, byte[] arguments)
    {
        if (arguments.Length != 12 || BitConverter.ToUInt32(arguments) != 2)
        {
            client.Send(Script2002.Chat("The allegiance request could not be read."));
            ShowAllegianceProfile(client, 0);
            return;
        }
        var target = BitConverter.ToUInt64(arguments, 4);
        // The Legions game asks again at once after every answer (about 40 times a second, with the panel closed too, 9 December 2026): the panel
        // has the answer already, so the same question inside two seconds is not answered again.
        if (client.AllegianceAnsweredTarget == target && Elapsed - client.AllegianceAnsweredAt < 2f) return;
        client.AllegianceAnsweredTarget = target; client.AllegianceAnsweredAt = Elapsed;
        var member = ShowAllegianceProfile(client, target);
        if (target != 0 && target != member.Id)
            client.Send(Script2002.Chat("That character is not available. Showing your allegiance."));
    }

    private SavedCharacter AllegianceProfileMember(Connection client, ulong target)
    {
        var viewer = client.Playing!;
        if (target == 0 || target == viewer.Id || CharacterById(target) is not { } member) return viewer;
        if (MonarchOf(viewer).Id == MonarchOf(member).Id || IsAllegianceOnline(member) && client.Visible.Contains(target)) return member;
        return viewer;
    }

    private bool IsAllegianceOnline(SavedCharacter member) =>
        _clients.Values.Any(client => client.Playing == member && client.AnnouncedToFriends);

    private SavedCharacter ShowAllegianceProfile(Connection client, ulong target)
    {
        var member = AllegianceProfileMember(client, target);
        client.AllegianceProfileTarget = member == client.Playing ? 0 : member.Id;
        SendAllegianceProfile(client, member);
        return member;
    }

    private void SendAllegianceProfile(Connection client, SavedCharacter member)
    {
        if (Experiment.Has("ally") && _characters.All.Where(c => c != member).ToArray() is { Length: >= 2 } others)
        {
            // EXPERIMENT: a made-up allegiance (a patron who is also the monarch, and one vassal) to see the populated profile in the real game.
            client.Send(Social2002.Allegiance(member, others[0], others[0], [others[1]], _ => true));
            return;
        }
        var patron = CharacterById(member.Patron);
        var vassals = _characters.All.Where(c => c.Patron == member.Id)
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        client.Send(patron is null && vassals.Length == 0
            ? Social2002.Unaffiliated()
            : Social2002.Allegiance(member, patron, MonarchOf(member), vassals, IsAllegianceOnline));
    }

    private void RefreshAllegiancePanels(ulong monarch, ulong formerVassal = 0)
    {
        foreach (var client in _clients.Values)
        {
            if (!client.SceneReady || client.Playing is not { } member) continue;
            var root = MonarchOf(member).Id;
            var selected = CharacterById(client.AllegianceProfileTarget);
            var selectedRoot = selected is null ? 0 : MonarchOf(selected).Id;
            if (root == monarch || (formerVassal != 0 && root == formerVassal) ||
                selectedRoot == monarch || (formerVassal != 0 && selectedRoot == formerVassal))
                ShowAllegianceProfile(client, client.AllegianceProfileTarget);
        }
    }

    private void AnnounceAllegiancePresence(SavedCharacter member)
    {
        var monarch = MonarchOf(member);
        if (monarch != member || _characters.All.Any(c => c.Patron == member.Id))
            RefreshAllegiancePanels(monarch.Id);
    }

    private void RefreshAllegianceExperience(SavedCharacter vassal, SavedCharacter patron)
    {
        foreach (var client in _clients.Values)
        {
            if (!client.SceneReady || client.Playing is null) continue;
            var member = CharacterById(client.AllegianceProfileTarget) ?? client.Playing;
            if (member == patron || member == vassal || member.Patron == vassal.Id)
                ShowAllegianceProfile(client, client.AllegianceProfileTarget);
        }
    }

    private void CreateFellowship(Connection client, byte[] arguments)
    {
        if (!Social2002.TryReadCreate(arguments, out var name, out var social))
        { Log.Warn($"Fellowship create could not be read ({arguments.Length} bytes): {Convert.ToHexString(arguments)}"); client.Send(Script2002.Chat("Use a fellowship name of 1 to 32 letters, digits, spaces, apostrophes or hyphens.")); return; }
        StartFellowship(client, name, social);
    }

    /// <summary>A fellowship founded by this player (the Fellowship panel's create; a development world's @fcreate NAME).</summary>
    private void StartFellowship(Connection client, string name, bool social)
    {
        if (client.Fellowship is { } existing)
        {
            client.Send(Social2002.Fellowship(existing));
            client.Send(Script2002.Chat("You already belong to a fellowship."));
            return;
        }
        if (_clients.Values.Any(c => c.FellowshipName?.Equals(name, StringComparison.OrdinalIgnoreCase) == true))
        { client.Send(Script2002.Chat("That fellowship name is already in use.")); return; }
        var character = client.Playing!;
        var group = new FellowshipGroup { Name = name, Social = social, Leader = character.Id };
        group.Members.Add(client);
        group.JoinedAt[character.Id] = WireTime;
        client.Fellowship = group;
        SendFellowship(group);
        client.Send(Script2002.Chat($"You created {name}. Invite others with @invite NAME; experience from kills is shared with fellows nearby.", 8));
        Log.Info($"{character.Name} created fellowship '{name}' (social: {social}).");
    }

    /// <summary>The game's leave request (and logging out): this player leaves; the last one out ends the fellowship.</summary>
    private void LeaveFellowship(Connection client)
    {
        if (client.Fellowship is null) { client.Send(Script2002.Call(0x820C0028, [])); return; }
        RemoveFromFellowship(client);
    }
}

/// <summary>
/// 6330 social layouts recovered from portal.dat 0x56000005. These intentionally do not use the longer later-client
/// AllegianceProfile/Fellowship/FellowVitals classes. See CLIENT-NOTES-2002.md for the constructors and adapter methods.
/// </summary>
internal static class Social2002
{
    /// <summary>
    /// The Legions client's AllegianceProfile (7160 package 0x1B5, 13 words: AC2RE AllegianceProfile) of a character with no allegiance: nothing
    /// named, nobody online. The 2002 profile had 5 words; the Legions client refuses an object of another size and its Allegiance tab stayed on
    /// "Waiting for response from server".
    /// </summary>
    internal static RawMessage Unaffiliated() => Script2002.Call(0x8203002E, Script2002.Build(w => Script2002.Graph(w,
        Script2002.Object(0x1B5, [Script2002.Ref(Script2002.Null), Script2002.Ref(Script2002.Null), Script2002.Ref(Script2002.Null), Script2002.Ref(Script2002.Null),
            Script2002.Int(0), Script2002.Int(0), Script2002.Ref(Script2002.Null), Script2002.Ref(Script2002.Null), Script2002.Ref(Script2002.Null),
            Script2002.Int(0), Script2002.Int(0), Script2002.Int(0), Script2002.Ref(Script2002.Null)]))));

    private static Script2002.Heap NativeText(uint type, Action<AC2Writer> write)
    {
        var bytes = Script2002.Build(write);
        if (bytes.Length % 4 != 0) throw new InvalidDataException("Unaligned social text.");
        return Script2002.Native(type, Enumerable.Range(0, bytes.Length / 4).Select(i => BitConverter.ToUInt32(bytes, i * 4)).ToArray());
    }

    internal static RawMessage Allegiance(SavedCharacter member, SavedCharacter? patron, SavedCharacter monarch,
        IReadOnlyList<SavedCharacter> vassals, Func<SavedCharacter, bool> isOnline)
    {
        string Label(SavedCharacter character) => isOnline(character) ? character.Name : $"Offline: {character.Name}";
        return Profile((member, Label(member)), patron is null ? null : (patron, Label(patron)), monarch,
            vassals.Select(vassal => (vassal, Label(vassal))).ToArray());
    }

    private static RawMessage Profile((SavedCharacter Character, string Label) member, (SavedCharacter Character, string Label)? patron,
        SavedCharacter? monarch, IReadOnlyList<(SavedCharacter Character, string Label)> vassals)
    {
        // The Legions AllegianceProfile (13 words) and AllegianceData (14 words), AC2RE's layouts, which the 7160 library sizes confirm. Heap
        // references are one-based; the profile is the first object.
        var objects = new List<Script2002.Heap> { null! };
        uint Add(Script2002.Heap heap) { objects.Add(heap); return (uint)objects.Count; }
        uint Text(string value) => Add(NativeText(0x6A, writer => new StringInfo(value).write(writer)));
        uint Title() => Add(NativeText(0x76, writer => writer.Write("", Encoding.Unicode)));
        bool Online(string label) => !label.StartsWith("Offline:");
        uint Row(SavedCharacter character, string label)
        {
            var title = Title();
            var name = Text(label);
            var passed = monarch is null ? 0ul : character.AllegianceExperiencePassed;
            return Add(Script2002.Object(0x1B1, [.. Script2002.Long(passed), Script2002.Int((uint)character.Species), Script2002.Int(character.Level),
                Script2002.Ref(title), Script2002.Int((uint)character.Sex), .. Script2002.Long(0), Script2002.Int(0),
                ((uint)character.Id, 0x82), ((uint)(character.Id >> 32), 0xCD), Script2002.Int(0), Script2002.Int(0), Script2002.Ref(name)]));
        }

        var memberRef = Row(member.Character, member.Label);
        var patronRef = patron is { } parent ? Row(parent.Character, parent.Label) : Script2002.Null;
        var monarchRef = monarch is null ? Script2002.Null : monarch == member.Character ? memberRef : monarch == patron?.Character ? patronRef : Row(monarch, monarch.Name);
        var vassalRows = vassals.Select(vassal => Row(vassal.Character, vassal.Label)).ToArray();
        var vassalList = Add(Script2002.Native(0x65, [(uint)vassalRows.Length, .. vassalRows]));
        var vassalOnline = Add(Script2002.Native(0x0A, [(uint)vassals.Count, .. vassals.Select(v => Online(v.Label) ? 1u : 0u)]));
        var officers = Add(Script2002.Native(11787, Script2002.TableHeader(0))); // LAHashSet in the 7160 library (AC2RE's enum says 6856, a later build)
        var title = Text(monarch is null ? "" : $"{monarch.Name}'s Allegiance");
        var motd = Text("");
        objects[0] = Script2002.Object(0x1B5, [Script2002.Ref(title), Script2002.Ref(patronRef), Script2002.Ref(memberRef), Script2002.Ref(monarchRef),
            Script2002.Int(Online(member.Label) ? 1u : 0u), Script2002.Int(patron is { } p && Online(p.Label) ? 1u : 0u), Script2002.Ref(vassalList),
            Script2002.Ref(vassalOnline), Script2002.Ref(motd), Script2002.Int(monarch is null || Online(monarch == member.Character ? member.Label : monarch.Name) ? 1u : 0u),
            Script2002.Int(0), Script2002.Int((uint)(vassals.Count + 1 + (patron is null ? 0 : 1))), Script2002.Ref(officers)]);
        return Script2002.Call(0x8203002E, Script2002.Build(writer => Script2002.Graph(writer, objects.ToArray())));
    }

    /// <summary>
    /// The fellowship as the 2002 panel reads it: the Fellowship object, its LRHash of members (character identity → the
    /// member's Fellow object), then for each member its Fellow, FellowVitals and name, then the fellowship's name. With one
    /// member this is exactly the layout the replay pins down (six objects).
    /// </summary>
    internal static RawMessage Fellowship(FellowshipGroup group)
    {
        var members = group.Members.Where(m => m.Playing is not null).Select(m => m.Playing!).ToList();
        var nameRef = (uint)(3 + 3 * members.Count);
        var hash = new List<uint> { 0x02000000u | (uint)members.Count };
        for (var i = 0; i < members.Count; i++) { hash.Add((uint)members[i].Id); hash.Add((uint)(members[i].Id >> 32)); hash.Add((uint)(3 + 3 * i)); }
        var objects = new List<Script2002.Heap>
        {
            // Fellowship: flags, chat-room id, LRHash members, leader identity (two words), WPString name.
            // The Legions client's Fellowship (AC2RE Fellowship) starts with the last looting claimant's identity, which 2002 has not.
            Script2002.Object(0x1F0, (0, 0x82), (0, 0xCD), Script2002.Int(group.Social ? 1u : 0u), Script2002.Int(0), Script2002.Ref(2),
                ((uint)group.Leader, 0x82), ((uint)(group.Leader >> 32), 0xCD), Script2002.Ref(nameRef)),
            Script2002.Native(0x40, hash.ToArray())
        };
        for (var i = 0; i < members.Count; i++)
        {
            var c = members[i];
            var joined = BitConverter.DoubleToUInt64Bits(group.JoinedAt.GetValueOrDefault(c.Id));
            var at = (uint)(3 + 3 * i);
            // Fellow: join time (double), level, vitals, StringInfo name.
            objects.Add(Script2002.Object(0x1EE, ((uint)joined, 0xC3), ((uint)(joined >> 32), 0xCD), Script2002.Int(c.Level),
                Script2002.Ref(at + 1), Script2002.Ref(at + 2)));
            // 6330 FellowVitals: health, maximum health, vigor, maximum vigor (no cell or PvP damage fields).
            // Legions FellowVitals (AC2RE): max health, cell, health, PK damage, max vigor, vigor, PK vigor loss.
            objects.Add(Script2002.Object(0x1EF, Script2002.Int(c.HealthCap), Script2002.Int(c.Position?.Cell ?? 0), Script2002.Int(c.Health), Script2002.Int(0),
                Script2002.Int(c.VigorCap), Script2002.Int(c.Vigor), Script2002.Int(0)));
            objects.Add(NativeText(0x6A, data => new StringInfo(c.Name).write(data)));
        }
        objects.Add(NativeText(0x76, data => data.Write(group.Name, Encoding.Unicode)));
        return Script2002.Call(0x820C002B, Script2002.Build(w => Script2002.Graph(w, objects.ToArray())));
    }

    /// <summary>
    /// The game's own invitation to a fellowship (2 December 2026, your "the fellowship and other UI icons were not actively working ... on the other
    /// laptop"): the Accept and Decline dialog of the game's Fellowship window (RequestRecruitment, 0x820C002E), in place of only a line in the
    /// chat telling the invited player to type @accept. The arguments are AC2RE's RequestRecruitmentCEvt: the fellowship's name, the leader's
    /// name (both native text) and the leader's identity.
    /// </summary>
    internal static RawMessage RequestRecruitment(string fellowship, string leader, ulong leaderId) =>
        Script2002.Call(0x820C002E, Script2002.Build(w => { Script2002.Text(w, fellowship); Script2002.Text(w, leader); Script2002.Identity(w, leaderId); }));

    /// <summary>The invitation is over (answered, or run out): the dialog goes (ExpireRecruitment, 0x820C0031, the leader's identity).</summary>
    internal static RawMessage ExpireRecruitment(ulong leaderId) =>
        Script2002.Call(0x820C0031, Script2002.Build(w => Script2002.Identity(w, leaderId)));

    /// <summary>
    /// The create request, in either layout: 2002's (the social flag, then the name as a heap object) and Legions' (AC2RE
    /// CreateFellowshipSEvt: the looting method first, then the social flag, then the name; so the name's heap header stands two words
    /// later). The header is found by its words, and the social flag is the word before it.
    /// </summary>
    internal static bool TryReadCreate(byte[] arguments, out string name, out bool social)
    {
        name = ""; social = false;
        if (arguments.Length is < 40 or > 120 || arguments.Length % 4 != 0) return false;
        uint W(int i) => BitConverter.ToUInt32(arguments, i * 4);
        var h = -1;
        foreach (var at in new[] { 2, 4 })
            if (arguments.Length >= (at + 6) * 4 && W(at) == 5 && W(at + 1) == 1 && W(at + 2) is not (0 or uint.MaxValue) &&
                W(at + 3) == 0x44000100 && W(at + 4) == 0 && W(at + 5) == 0xFFFF0076 && W(at - 1) <= 1) { h = at; break; }
        if (h < 0) return false;
        var start = (h + 6) * 4; // the name's length (16 bits), then its encrypted characters
        var length = BitConverter.ToUInt16(arguments, start);
        if (length is 0 or > 32) return false;
        var after = (start + 2 + length * 2 + 3) & ~3;
        if (after + 4 != arguments.Length || BitConverter.ToUInt32(arguments, after) != 0) return false;
        var text = arguments.AsSpan(start + 2, length * 2).ToArray();
        AC2Crypto.decrypt(text, 0, text.Length);
        name = Encoding.Unicode.GetString(text).Trim();
        if (name.Length == 0 || name.Any(c => !char.IsLetterOrDigit(c) && c != ' ' && c != (char)39 && c != '-')) return false;
        social = W(h - 1) == 1;
        return true;
    }
}
