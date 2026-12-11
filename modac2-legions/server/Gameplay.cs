using AC2RE.Definitions;

namespace MODAC2.Server;

internal sealed partial class GameServer
{
    private void HandleScript(Connection client, AC2Reader data)
    {
        var function = data.ReadUInt32();
        var size = data.ReadUInt32();
        if (size > 65536 || size != data.BaseStream.Length - data.BaseStream.Position)
            throw new InvalidDataException("Invalid script argument length.");
        var character = client.Playing!;
        // Everything the real game asks for goes to the log file: the first few of each kind in full, then now and then.
        // (A request the server does not understand yet can then be read from the log after a play session.)
        // The settings and shortcut uploads (0x8212....) are rare and are what the quickslot work needs, so every one is written out.
        var seen = _scriptRequests[function] = _scriptRequests.GetValueOrDefault(function) + 1;
        if (seen <= 6 || seen % 200 == 0 || function >> 16 == 0x8212 && function is not 0x82120016)
        {
            // Up to 1 KB, so a whole request can be rebuilt from the log (an inventory one is 240 bytes).
            var preview = Convert.ToHexString(data.ReadBytes((int)Math.Min(size, 1024)));
            data.BaseStream.Position -= preview.Length / 2;
            Log.Trace($"request 0x{function:X8} #{seen} from {character.Name}, {size} bytes: {preview}");
        }
        uint Integer() { if (data.ReadUInt32() != 1) throw new InvalidDataException("Expected script integer."); return data.ReadUInt32(); }
        ulong Identity() { if (data.ReadUInt32() != 2) throw new InvalidDataException("Expected script identity."); return data.ReadUInt64(); }
        switch (function)
        {
            // The coin drag the game's "Make Coins" dialog sends (Money::DragFromMoneyBag: the container, which is 0 for the ground, the slot and the
            // quantity). The world has no coin item to put down, so the pyreal stay in the purse.
            case 0x820F0001:
                data.ReadBytes((int)size);
                client.Send(Script2002.Chat("Pyreal cannot be dropped on the ground. Spend it at a shop or give it to someone.", 8));
                break;
            case 0x82030005:
                QueryAllegiance(client, data.ReadBytes((int)size));
                break;
            // The Allegiance window's swear, accept, decline and break (SocietyGameplay.cs): the chosen player's identity.
            case 0x8203000A or 0x8203001C or 0x82030029 or 0x82030009:
                HandleAllegianceRequest(client, function, data.ReadBytes((int)size));
                break;
            case 0x82060006 when size == 28:
                AddCraftIngredient(client, Identity(), Integer(), Integer());
                break;
            case 0x82060006 when size == 36:
                var spinner = Integer();
                AddCraftIngredient(client, Identity(), Integer(), Integer(), spinner);
                break;
            case 0x82060012:
                ExecuteCraftRequest(client, data);
                break;
            // The Craft tab's raise in the 7160 game (CCraftSystem -> WM_Craft:30 -> 0x8206002E): the craft skill's data ID (CraftingGameplay.cs).
            case 0x8206002E when size == 8:
                RaiseCraftSkill(client, Integer());
                break;
            // The game's own trade window (TradeGameplay.cs): the retail trade requests, which the 2002 game sends with the same numbers.
            case 0x8215002F when size == 12: OpenTrade(client, Identity()); break;               // OpenTradeNegotiations: the player
            case 0x82150015 when size == 20: var tradeAmount = Integer(); OfferTradeItem(client, tradeAmount, Identity()); break; // amount, item
            case 0x8215003F when size == 12: RevokeTradeItem(client, Identity()); break;         // RevokeTradeItem: the item
            case 0x82150035: data.ReadBytes((int)size); AcceptTrade(client); break;              // AcceptTrade: the game's view of the trade
            case 0x82150023: data.ReadBytes((int)size); DeclineTrade(client); break;
            case 0x8215002E: data.ReadBytes((int)size); ResetTrade(client); break;
            case 0x8215003E: data.ReadBytes((int)size); CloseTrade(client); break;               // CloseTradeNegotiations
            case 0x82150016: data.ReadBytes((int)size); break;                                    // QueryTrade: answered by the window's own state
            case 0x820C001B:
                CreateFellowship(client, data.ReadBytes((int)size));
                break;
            case 0x820C001C or 0x820C0003:
                if (size != 0) client.Send(Script2002.Chat("The fellowship request could not be read."));
                else if (function == 0x820C0003) DisbandFellowship(client);
                else LeaveFellowship(client);
                break;
            // The panel's recruit and dismiss (a character's identity) and the invitee's accept and decline. Not yet seen from
            // the real game: their arguments are read the way the other identity requests are, and logged in full above.
            case 0x820C0015 or 0x820C000E when size == 12:
                var fellow = Identity();
                var who = _clients.Values.FirstOrDefault(c => c.Playing?.Id == fellow && c.SceneReady);
                if (function == 0x820C0015) InviteToFellowship(client, who); else DismissFromFellowship(client, who);
                break;
            case 0x820C000D or 0x820C001A:
                AnswerInvitation(client, accept: function == 0x820C000D, fromDialog: true);
                break;
            case 0x820E004F or 0x820E0015:
                var equipmentData = data.ReadBytes((int)size);
                if (Experiment.Has("eqlog")) Log.Info($"EQLOG request 0x{function:X8} ({size} bytes): {Convert.ToHexString(equipmentData)}");
                if (!EquipmentRequest.TryRead(function, equipmentData, out var equipment))
                {
                    Log.Info($"Inventory request rejected 0x{function:X8} ({size} bytes): {Convert.ToHexString(equipmentData.AsSpan(0, Math.Min(equipmentData.Length, 256)))}");
                    client.Send(Script2002.Chat("The inventory request could not be read."));
                }
                else
                {
                    client.EquipWords = equipment.Words; // the acknowledgements are written in the layout the game sent
                    if (!ChangeEquipment(client, equipment, (byte[])equipmentData.Clone()))
                    {
                        // A refusal still has to finish the game's pending action: echo its own descriptor with the error word
                        // (InvEquipDesc.error: word 12 of the 2002 layout, 13 of Legions'). A success is answered by the acknowledgement
                        // ChangeEquipment sends.
                        BitConverter.GetBytes(1032u).CopyTo(equipmentData, 32 + equipment.ErrorWord * 4);
                        client.Send(Script2002.Call(equipment.Equip ? 0x820E0051u : 0x820E0056u, equipmentData));
                    }
                }
                break;
            case 0x82160016:
                ReadWorldUse(client, data);
                break;
            case 0x820E000C or 0x820E0047 or 0x820E0068 or 0x820E006C:
                var lootData = data.ReadBytes((int)size);
                if (!LootRequest.TryRead(function, lootData, out var lootRequest))
                    client.Send(Script2002.Chat("The loot request could not be read."));
                else HandleLootRequest(client, lootRequest);
                break;
            case 0x820E0036:
                var takeData = data.ReadBytes((int)size);
                if (LootRequest.LooksLikeLoot(function, takeData))
                {
                    if (!LootRequest.TryRead(function, takeData, out var takeRequest))
                        client.Send(Script2002.Chat("The loot request could not be read."));
                    else HandleLootRequest(client, takeRequest);
                }
                else MovePackItem(client, function, takeData);
                break;
            case 0x820E0049:
                MovePackItem(client, function, data.ReadBytes((int)size));
                break;
            case 0x820F0002:
                var sellData = data.ReadBytes((int)size);
                if (!SellRequest.TryRead(sellData, out var sellRequest))
                    client.Send(Script2002.Chat("The sell request could not be read."));
                else SellInventoryItem(client, sellRequest);
                break;
            case 0x8207000E:
                ResurrectPlayer(client);
                break;
            case 0x82120016 or 0x82040001:
                Select(client, Identity());
                break;
            case 0x82140002 or 0x82140007 or 0x8214000C:
                ChangeSkill(client, function, Integer());
                break;
            case 0x82140001: // the skills window's cancel button for an untraining in progress
                CancelUntraining(client);
                break;
            case 0x82040008:
                if (size == 12) Select(client, Identity());
                SetCombat(client, true);
                break;
            case 0x82040010 or 0x82040025:
                SetCombat(client, false);
                break;
            case 0x8204000B:
                var request = Integer(); var skillId = Integer(); var skillTarget = Identity();
                try {
                    if (character.Health == 0) { client.Send(Script2002.Chat("You cannot use skills while dead.")); break; }
                    if (!character.Skills.ContainsKey(skillId)) { client.Send(Script2002.Chat("Train this skill first.")); break; }
                    if (character.UntrainingSkill == skillId) { client.Send(Script2002.Chat("You cannot use that skill because it is being untrained.")); break; }
                    var cooldown = SkillCooldownRemaining(character, skillId);
                    if (cooldown > 0) { client.Send(Script2002.Chat($"This skill is still recharging. Try again in {Math.Ceiling(cooldown)} seconds.")); break; }
                    if (_world?.Population.Skills.TryGetValue(skillId, out var skill) == true) {
                        if (!CheckSkillState(client, character, skill, skillTarget)) break;
                        // The game data's vigor cost, a quarter on Kingsland's curve (KingslandScale; the 2002 skills name none).
                        var vigorCost = KingslandScale.Vigor((uint)Math.Max(0,
                            SkillEffect.Modify(character.Effects, 0x40128, skill.Vigor) * (1 - CraftGearBonus(character, 0x40261) / 100) *
                            SkillEffect.Factor(character.Effects, SkillEffect.VigorCost))); // Imbalance (build 172)
                        if (character.Vigor < vigorCost) { client.Send(Script2002.Chat("You do not have enough vigor.")); break; }
                        if (skillId == 0x343) { RecallToLifestone(client, skill); break; }
                        // A kingdom skill Kingsland works itself (Awe, Refresh, Call, ...: KingdomGameplay.cs); the others go on below.
                        if (UseKingdomSkill(client, character, skill, skillTarget) is { } kingdomUse)
                        {
                            if (kingdomUse) { character.Vigor -= Math.Min(character.Vigor, vigorCost); _characters.Save(); Script2002.SendVitals(client, character); }
                            break;
                        }
                        if ((skill.ActiveFlags & NonDamagingSkill) != 0)
                        {
                            // Heals, curses, stuns: the skill's own effects, read from its record (nothing is spent if none applies).
                            if (!UseEffectSkill(client, character, skill, skillTarget)) break;
                        }
                        else
                        {
                            ChangeTarget(client, skillTarget);
                            if (!Attack(client, skillId, out var struck)) break;
                            if (struck is not null) ApplyToCreature(client, character, skill, struck);
                            ApplyToPlayer(client, character, skill, EffectsOf(skill.UserEffects), client, userEffects: true);
                        }
                        character.Vigor -= Math.Min(character.Vigor, vigorCost);
                        StartSkillCooldown(character, skill);
                        _characters.Save();
                        Script2002.SendVitals(client, character);
                    } else client.Send(Script2002.Chat("This skill's effect is not supported by the installed game data."));
                } finally {
                    client.Send(Script2002.Call(0x82040019, Script2002.Build(w => Script2002.Integer(w, request))));
                }
                break;
            case 0x82050006: // say: the Legions game sends the chat flags (an Integer) first, then the StringInfo; the 6330 one sent the text alone
                Script2002.SkipChatFlags(data);
                var text = Script2002.ReadText(data);
                if (data.BaseStream.Position != data.BaseStream.Length) throw new InvalidDataException("Trailing chat data.");
                Say(client, character, text);
                break;
            case 0x8205000B when size == 8:
                PerformEmote(client, Integer());
                break;
            case 0x82050002:
                Script2002.SkipChatFlags(data);
                var message = Script2002.ReadText(data);
                var recipient = Script2002.ReadText(data);
                if (data.BaseStream.Position != data.BaseStream.Length) throw new InvalidDataException("Trailing tell data.");
                var target = _clients.Values.FirstOrDefault(c => c.Playing?.Name.Equals(recipient, StringComparison.OrdinalIgnoreCase) == true);
                if (target is null) client.Send(Script2002.Chat($"{recipient} is not online."));
                else {
                    target.Send(Script2002.Chat($"{character.Name} tells you, \"{message}\"", 0x20));
                    client.Send(Script2002.Chat($"You tell {recipient}, \"{message}\"", 0x20));
                }
                break;
            case 0x820A0007: // Examination::QueryExaminationProfile: the examine panel waits for the profile
                HandleExamine(client, data.ReadBytes((int)size));
                break;
            case 0x82120018:
                SetShortcut(client, data.ReadBytes((int)size));
                break;
            case 0x8212000E: // the window and HUD layout (UISaveLocations): kept with the character, returned at login (UiLayout.cs)
                var layoutBody = data.ReadBytes((int)size);
                if (UiLayout.Read(layoutBody) is { } layout)
                {
                    if (UiLayout.Merge(character.UiLayout, layout)) _characters.Save();
                    if (client.ReportedMessages.Add(function))
                        Log.Info($"{character.Name}'s window layout kept ({character.UiLayout.Values.Sum(t => t.Count)} window(s)); it comes back at the next login.");
                }
                else if (client.ReportedMessages.Add(function))
                    Log.Info($"A window layout upload from {character.Name} could not be read ({size} bytes): {Convert.ToHexString(layoutBody)}");
                break;
            case 0x8212000C when size >= 8:
            {
                // The game's Options (WM_Player UploadGameOptions): packed values, each a tag and a word (Int 1, Float 3): the option
                // flags first (damage numbers 0x04, others' 0x08, map coordinates on the radar 0x10, ...), then the radar categories
                // and the damage-text range. The flags come back at the next login (Script2002.OptionsWords, bit 0x80).
                var body = data.ReadBytes((int)Math.Min(size, 64));
                if (BitConverter.ToUInt32(body, 0) == 1)
                {
                    var flags = BitConverter.ToUInt32(body, 4);
                    character.OptionsVersion = 1; // what the game has now, our accept flags included (Script2002.AcceptOptions)
                    if (character.GameOptions != flags)
                    {
                        Log.Info($"{character.Name}'s game options kept: flags 0x{flags:X} (damage numbers {((flags & 0x04) != 0 ? "on" : "off")}); " +
                                 $"they come back at the next login (the upload: {Convert.ToHexString(body)}).");
                        character.GameOptions = flags; _characters.Save();
                    }
                }
                else if (client.ReportedMessages.Add(function))
                    Log.Info($"A settings upload 0x{function:X8} from {character.Name} could not be read ({size} bytes): {Convert.ToHexString(body)}");
                break;
            }
            case 0x8212000C or 0x8212002D or 0x82120031:
                // The game uploading its other settings (chat and interface options, shortcuts): nothing to answer.
                if (client.ReportedMessages.Add(function))
                    Log.Info($"Ignored settings upload 0x{function:X8} ({size} bytes).");
                break;
            default:
                // Written out with its arguments, once per request, so the next missing feature can be read from the log.
                if (client.ReportedMessages.Add(function))
                    Log.Info($"Unhandled script function 0x{function:X8} from {character.Name} ({size} bytes): " +
                             Convert.ToHexString(data.ReadBytes((int)Math.Min(size, 1024))));
                break;
        }
    }
}
