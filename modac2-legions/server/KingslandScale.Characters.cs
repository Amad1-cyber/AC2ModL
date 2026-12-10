// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>Kingsland's power curve for saved characters (KingslandScale.cs has the curve itself, which the tests link alone).</summary>
internal static partial class KingslandScale
{
    /// <summary>
    /// A character saved in other units than the ones now in force brought over once (a dead one stays dead), within the maxima of the
    /// units it comes into. Up onto the curve (the game's own units, 0, to 1: what 0.4.59 did) when the curve is on; and, since 0.4.93
    /// (the curve is off unless MODAC2_KINGSLAND_SCALE=1), back to the game's own units (1 to 0): health divided by the curve at its
    /// level, vigor times 4, and the starting weapon's fixed 1 to 2 damage taken off (it fights as the 2002 weapon it is). True when it changed.
    /// </summary>
    public static bool Convert(SavedCharacter character) => Convert(character, Target);

    /// <summary>The same toward a given unit (1 the curve, 0 the game's own), for the tests, which run with the curve on.</summary>
    internal static bool Convert(SavedCharacter character, int target)
    {
        if (character.VitalsScale == target) return false;
        if (target == 1)
        {
            character.Health = Health(character.Health, character.Level);
            character.Vigor = Vigor(character.Vigor);
        }
        else
        {
            // Off the curve: the game's own units, and the 2002 start (no rolled health or vigor, no fixed damage on the starting weapon).
            character.Health = character.Health == 0 ? 0 : (uint)Math.Clamp(Math.Round(character.Health / Curve(character.Level), MidpointRounding.AwayFromZero), 1, uint.MaxValue);
            character.Vigor = character.Vigor == 0 ? 0 : (uint)Math.Clamp(Math.Round(character.Vigor * VigorDivisor, MidpointRounding.AwayFromZero), 1, uint.MaxValue);
            character.StartHealth = 0; character.StartVigor = 0;
            foreach (var item in character.Items.Where(i => i is { DamageLow: 1, DamageHigh: 2 }))
            {
                item.DamageLow = 0; item.DamageHigh = 0;
                item.Text = item.Text.Replace(" A starting weapon: 1 to 2 damage a blow.", "").Replace("A starting weapon: 1 to 2 damage a blow.", "").Trim();
            }
        }
        character.VitalsScale = target;
        if (target != Target) return true; // (a test's conversion toward the units not in force: the caps are worked out in the ones that are)
        character.Health = Math.Min(character.Health, character.HealthCap);
        character.Vigor = Math.Min(character.Vigor, character.VigorCap);
        return true;
    }
}
