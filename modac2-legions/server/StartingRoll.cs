// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// How a new character starts (0.4.69, your "players health and vigor start randomly from 5 to 20 hp maximum and vigor also 5 to
/// 20 maximum, also some start exp to distribute for skills ... a random amount of exp about 20 to 100 xp maximum" and "players
/// start with one native retail bow, sword or staff, bound to the player" and "some pyreal gold, 35 coins
/// to 75 coins maximum start random amounts of it one time for 1 player creation"): its maximum health and vigor at level 1, the
/// experience it has to spend on its skills, which native weapon it starts with (StartingKitGameplay.cs),
/// and its gold. Each level after keeps the difference from the level table's own start (10 health and 25 vigor at level 1), so a
/// hardy start stays hardy.
/// <para>MODAC2_CLASSIC_START=1 keeps the start every character had before (10 and 25, no experience, a weapon of each kind, and
/// no Beginner's Manual, ManualGameplay.cs): the replays, whose checks count on it, run with it.</para>
/// </summary>
internal static class StartingRoll
{
    /// <summary>The ranges, inclusive.</summary>
    public const int LeastHealth = 5, MostHealth = 20, LeastVigor = 5, MostVigor = 20, LeastExperience = 20, MostExperience = 100;
    public const int LeastGold = 35, MostGold = 75;

    /// <summary>The native retail starter weapon families available to Humans. Other species receive their native starter sword.</summary>
    public enum Weapon { Bow, Sword, Staff }

    public static bool Classic { get; } = Environment.GetEnvironmentVariable("MODAC2_CLASSIC_START") == "1";

    public readonly record struct Start(uint Health, uint Vigor, uint Experience, Weapon Weapon, uint Gold);

    public static Start Roll(Random dice) => Roll(dice, human: true);

    public static Start Roll(Random dice, bool human)
    {
        var health = (uint)dice.Next(LeastHealth, MostHealth + 1);
        var vigor = (uint)dice.Next(LeastVigor, MostVigor + 1);
        var experience = (uint)dice.Next(LeastExperience, MostExperience + 1);
        var choice = (Weapon)dice.Next(3);
        var weapon = human ? choice : Weapon.Sword;
        return new Start(health, vigor, experience, weapon, (uint)dice.Next(LeastGold, MostGold + 1));
    }
}
