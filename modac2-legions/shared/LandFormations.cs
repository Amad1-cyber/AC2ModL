namespace MODAC2.WorldCraft;

public enum CraftLandForm
{
    Flat,
    Hills,
    Valley,
    FoldMountains,
    FaultBlockMountains,
    DomeMountains,
    VolcanicMountains,
    PlateauMountains,
    UpwarpedMountains,
    Mesa,
    Butte,
    Tepui,
    Inselberg,
    Cuesta,
    Hogback,
    TowerKarst,
    Drumlin,
    Esker,
    Nunatak,
    PyramidalPeak,
    Arete,
    Pingo,
    Knoll,
    Kuppe,
    VolcanicPlug,
    Tuya,
    Dune,
    Fell,
    Mound
}

public enum LandRockZone
{
    Lowland,
    Shoulder,
    RockSlope,
    Cliff,
    CapRock,
    GlacialIce,
    Sand
}

/// <summary>
/// Procedural geological landforms for World Craft 1 and Remastery terrain synthesis: covers all Major Mountain Types,
/// Erosional & Flat-Topped Formations, Glacial & Permafrost Hills and Peaks, and Small & General Hill Types.
/// </summary>
public static class LandFormations
{
    public static string DisplayName(CraftLandForm form) => form switch
    {
        CraftLandForm.Flat => "Flat plain",
        CraftLandForm.Hills => "Hills (rolling composite)",
        CraftLandForm.Valley => "Valley",
        CraftLandForm.FoldMountains => "Major · Fold mountains",
        CraftLandForm.FaultBlockMountains => "Major · Fault-block mountains",
        CraftLandForm.DomeMountains => "Major · Dome mountains",
        CraftLandForm.VolcanicMountains => "Major · Volcanic mountains",
        CraftLandForm.PlateauMountains => "Major · Plateau (erosional) mountains",
        CraftLandForm.UpwarpedMountains => "Major · Upwarped mountains",
        CraftLandForm.Mesa => "Erosional · Mesa",
        CraftLandForm.Butte => "Erosional · Butte",
        CraftLandForm.Tepui => "Erosional · Tepui",
        CraftLandForm.Inselberg => "Erosional · Inselberg (monadnock)",
        CraftLandForm.Cuesta => "Erosional · Cuesta",
        CraftLandForm.Hogback => "Erosional · Hogback",
        CraftLandForm.TowerKarst => "Erosional · Tower karst",
        CraftLandForm.Drumlin => "Glacial · Drumlin",
        CraftLandForm.Esker => "Glacial · Esker",
        CraftLandForm.Nunatak => "Glacial · Nunatak",
        CraftLandForm.PyramidalPeak => "Glacial · Pyramidal peak (horn)",
        CraftLandForm.Arete => "Glacial · Arête",
        CraftLandForm.Pingo => "Glacial · Pingo",
        CraftLandForm.Knoll => "Hill · Knoll (hillock)",
        CraftLandForm.Kuppe => "Hill · Kuppe",
        CraftLandForm.VolcanicPlug => "Hill · Volcanic plug (neck)",
        CraftLandForm.Tuya => "Hill · Tuya",
        CraftLandForm.Dune => "Hill · Dune",
        CraftLandForm.Fell => "Hill · Fell",
        CraftLandForm.Mound => "Hill · Mound (tumulus)",
        _ => form.ToString()
    };

    public static (double Height, LandRockZone Zone) Sample(CraftLandForm form, double u, double v, double azimuthRad = 0.45, int seed = 1)
    {
        var cx = u - 0.5;
        var cy = v - 0.5;
        var ca = Math.Cos(azimuthRad);
        var sa = Math.Sin(azimuthRad);
        var xr = cx * ca + cy * sa;
        var yr = -cx * sa + cy * ca;
        var r = Math.Sqrt(cx * cx + cy * cy);
        var rn = Math.Min(1.0, r / 0.5);
        var nLow = Fbm(xr * 3.1 + 1.7, yr * 3.1 + 3.4, seed, 3);
        var nFine = Fbm(xr * 7.3 + 5.1, yr * 7.3 + 2.9, seed + 17, 3);
        var ridged = RidgedFbm(xr * 3.6 + 2.3, yr * 3.6 + 4.7, seed + 31, 4);

        switch (form)
        {
            case CraftLandForm.Flat:
                return (0, LandRockZone.Lowland);

            case CraftLandForm.Valley:
            {
                var axis = Math.Abs(xr * 2.0 + 0.14 * Math.Sin(yr * Math.Tau * 1.4));
                var h = Clamp01(Math.Pow(axis, 1.45) * 0.88 + 0.12 * nLow);
                return (h, h > 0.68 ? LandRockZone.RockSlope : h > 0.35 ? LandRockZone.Shoulder : LandRockZone.Lowland);
            }

            case CraftLandForm.Hills:
            {
                var h = Clamp01(0.45 + 0.28 * Math.Sin(Math.Tau * u) * Math.Cos(Math.Tau * v) +
                    0.16 * Math.Sin(2 * Math.Tau * (u + v)) + 0.12 * nLow);
                return (h, h > 0.72 ? LandRockZone.Shoulder : LandRockZone.Lowland);
            }

            case CraftLandForm.FoldMountains:
            {
                var env = Math.Pow(Math.Max(0, 1 - rn * rn * 0.82), 0.9);
                var warp = 0.22 * (nLow - 0.5) + 0.08 * Math.Sin(yr * Math.PI * 3.0);
                var folds = Math.Pow(Math.Abs(Math.Cos((xr * 3.4 + warp) * Math.PI)), 0.72);
                var cross = 0.65 + 0.35 * Math.Cos(yr * Math.PI * 2.2 + 0.5 * nLow);
                var h = Clamp01(env * (0.28 + 0.54 * folds * cross + 0.24 * ridged));
                return (h, h > 0.76 ? LandRockZone.Cliff : h > 0.45 ? LandRockZone.RockSlope : LandRockZone.Shoulder);
            }

            case CraftLandForm.FaultBlockMountains:
            {
                var env = Smoothstep(1.0, 0.2, rn);
                var phase = ((xr + 0.55 + 0.09 * (nLow - 0.5)) * 2.1);
                var f = phase - Math.Floor(phase);
                // Steep normal fault scarp on leading edge (f in 0..0.18), gentle dipping backslope on (0.18..1.0)
                var scarp = Smoothstep(0.0, 0.18, f);
                var dip = 1.0 - Math.Pow((f - 0.18) / 0.82, 0.9);
                var blockH = f < 0.18 ? scarp : dip;
                var zone = f is > 0.01 and < 0.18 ? LandRockZone.Cliff : blockH > 0.48 ? LandRockZone.RockSlope : LandRockZone.Shoulder;
                var h = Clamp01(env * (0.14 + 0.72 * blockH + 0.16 * ridged));
                return (h, zone);
            }

            case CraftLandForm.DomeMountains:
            {
                var dome = Math.Pow(Math.Max(0, 1 - rn * rn), 1.45);
                var theta = Math.Atan2(yr, xr);
                var radialGully = Math.Abs(Math.Sin(theta * 5.0 + 1.6 * nLow)) * 0.12 * rn * (1 - rn);
                var h = Clamp01(dome * (0.92 + 0.08 * nFine) - radialGully);
                return (h, h > 0.72 ? LandRockZone.RockSlope : h > 0.32 ? LandRockZone.Shoulder : LandRockZone.Lowland);
            }

            case CraftLandForm.VolcanicMountains:
            {
                var cone = Math.Exp(-rn * 2.85) * 1.04;
                var crater = rn < 0.16 ? -0.24 * Math.Cos((rn / 0.16) * Math.PI * 0.5) : 0.0;
                var rim = 0.08 * Math.Exp(-Math.Pow((rn - 0.17) / 0.06, 2));
                var flankCone = 0.24 * Math.Exp(-Math.Pow(Dist(xr - 0.24, yr + 0.16) / 0.11, 2));
                var hills = 0.14 * Math.Exp(-rn * 1.1) * (0.5 + 0.5 * nLow);
                var h = Clamp01(cone + crater + rim + flankCone + hills + 0.06 * ridged * rn);
                var zone = rn < 0.19 ? LandRockZone.Cliff : h > 0.66 ? LandRockZone.GlacialIce : h > 0.34 ? LandRockZone.RockSlope : LandRockZone.Lowland;
                return (h, zone);
            }

            case CraftLandForm.PlateauMountains:
            {
                var mesa = Smoothstep(0.95, 0.45, rn);
                var g1 = Math.Abs(yr - 0.14 * Math.Sin(xr * 6.5));
                var g2 = Math.Abs(xr + 0.12 * Math.Cos(yr * 5.8) - 0.1);
                var gorge = Math.Min(Smoothstep(0.03, 0.14, g1), Smoothstep(0.03, 0.13, g2));
                var h = Clamp01(mesa * (0.18 + 0.76 * gorge) + 0.07 * nFine);
                var zone = gorge < 0.72 && mesa > 0.25 ? LandRockZone.Cliff : h > 0.65 ? LandRockZone.CapRock : LandRockZone.Shoulder;
                return (h, zone);
            }

            case CraftLandForm.UpwarpedMountains:
            {
                var arch = Math.Pow(Math.Max(0, 1 - rn * rn * 0.88), 1.3);
                var saddles = 0.16 * ridged * Math.Sin(Math.PI * (1 - rn));
                var h = Clamp01(arch * 0.86 + saddles + 0.06 * nLow);
                return (h, h > 0.68 ? LandRockZone.RockSlope : h > 0.30 ? LandRockZone.Shoulder : LandRockZone.Lowland);
            }

            case CraftLandForm.Mesa:
            {
                var rm = rn + 0.08 * (nLow - 0.5);
                double h;
                LandRockZone zone;
                if (rm <= 0.42) { h = 0.96 + 0.04 * nFine; zone = LandRockZone.CapRock; }
                else if (rm <= 0.54)
                {
                    var t = (rm - 0.42) / 0.12;
                    h = Lerp(0.96, 0.34, Smoothstep(0, 1, t)) + 0.03 * Math.Sin(t * Math.Tau * 2);
                    zone = LandRockZone.Cliff;
                }
                else { h = 0.34 * Math.Exp(-(rm - 0.54) * 4.2) + 0.04 * nLow; zone = rm < 0.72 ? LandRockZone.RockSlope : LandRockZone.Lowland; }
                return (Clamp01(h), zone);
            }

            case CraftLandForm.Butte:
            {
                var rm = rn + 0.06 * (nLow - 0.5);
                double h;
                LandRockZone zone;
                if (rm <= 0.17) { h = 0.97 + 0.03 * nFine; zone = LandRockZone.CapRock; }
                else if (rm <= 0.26) { h = Lerp(0.97, 0.38, Smoothstep(0.17, 0.26, rm)); zone = LandRockZone.Cliff; }
                else { h = 0.38 * Math.Exp(-(rm - 0.26) * 3.6) + 0.03 * nLow; zone = rm < 0.46 ? LandRockZone.RockSlope : LandRockZone.Lowland; }
                return (Clamp01(h), zone);
            }

            case CraftLandForm.Tepui:
            {
                var box = Math.Max(Math.Abs(xr) / 0.34, Math.Abs(yr) / 0.25) + 0.12 * (nLow - 0.5);
                var flatTop = Smoothstep(1.04, 0.86, box);
                var h = Clamp01(0.06 + 0.90 * flatTop + (flatTop > 0.9 ? 0.04 * nFine : 0.02 * nLow));
                var zone = flatTop is > 0.05 and < 0.92 ? LandRockZone.Cliff : flatTop >= 0.92 ? LandRockZone.CapRock : LandRockZone.Lowland;
                return (h, zone);
            }

            case CraftLandForm.Inselberg:
            {
                var d = Elliptic(xr, yr, 0.26, 0.18) + 0.04 * (nLow - 0.5);
                var mono = Math.Exp(-Math.Pow(Math.Max(0, d) / 0.85, 2.9));
                var h = Clamp01(0.03 + 0.93 * mono + 0.04 * nFine * mono);
                var zone = mono is > 0.12 and < 0.82 ? LandRockZone.Cliff : mono >= 0.82 ? LandRockZone.CapRock : LandRockZone.Lowland;
                return (h, zone);
            }

            case CraftLandForm.Cuesta:
            {
                var d = xr + 0.09 * Math.Sin(yr * Math.PI * 2.2) + 0.05 * (nLow - 0.5);
                double ridge;
                LandRockZone zone;
                if (d < 0)
                {
                    // Gentle dip slope rising gradually toward crest
                    ridge = Smoothstep(-0.42, 0.0, d);
                    zone = ridge > 0.55 ? LandRockZone.Shoulder : LandRockZone.Lowland;
                }
                else
                {
                    // Steep eroded cliff scarp face dropping rapidly
                    ridge = 1.0 - Smoothstep(0.0, 0.13, d);
                    zone = ridge > 0.15 ? LandRockZone.Cliff : LandRockZone.Lowland;
                }
                var h = Clamp01(Smoothstep(0.98, 0.45, rn) * (0.85 * ridge + 0.15 * ridged));
                return (h, zone);
            }

            case CraftLandForm.Hogback:
            {
                var d = Math.Abs(xr + 0.08 * Math.Sin(yr * Math.PI * 2.5) + 0.04 * (nLow - 0.5));
                var blade = Math.Exp(-Math.Pow(d / 0.12, 1.55)) * Smoothstep(0.48, 0.18, Math.Abs(yr));
                var h = Clamp01(blade * 0.90 + 0.10 * ridged * blade);
                return (h, blade > 0.24 ? LandRockZone.Cliff : LandRockZone.Shoulder);
            }

            case CraftLandForm.TowerKarst:
            {
                (double Px, double Py, double Rad, double H)[] towers =
                [
                    (0.00, 0.02, 0.11, 0.96), (-0.19, -0.10, 0.09, 0.84), (0.20, 0.08, 0.10, 0.90),
                    (-0.07, 0.21, 0.08, 0.74), (0.14, -0.19, 0.085, 0.78)
                ];
                var best = 0.0;
                foreach (var t in towers)
                {
                    var d = Dist(xr - t.Px, yr - t.Py) / t.Rad;
                    best = Math.Max(best, t.H * Math.Exp(-Math.Pow(d, 3.0)));
                }
                var h = Clamp01(0.03 + best * (0.94 + 0.06 * nFine));
                return (h, best is > 0.12 and < 0.78 ? LandRockZone.Cliff : best >= 0.78 ? LandRockZone.CapRock : LandRockZone.Lowland);
            }

            case CraftLandForm.Drumlin:
            {
                (double Px, double Py, double Sx, double Sy, double H)[] drums =
                [
                    (-0.04, 0.00, 0.24, 0.10, 0.95), (-0.18, -0.21, 0.19, 0.08, 0.72),
                    (0.14, 0.20, 0.21, 0.09, 0.78)
                ];
                var best = 0.0;
                foreach (var d in drums)
                {
                    var dx = xr - d.Px;
                    var len = dx < 0 ? d.Sx * 0.48 : d.Sx * 1.15; // blunt stoss head, tapered lee tail
                    var distSq = (dx * dx) / (len * len) + ((yr - d.Py) * (yr - d.Py)) / (d.Sy * d.Sy);
                    best = Math.Max(best, d.H * Math.Exp(-distSq * 1.35));
                }
                return (Clamp01(0.04 + best * 0.94 + 0.02 * nLow), best > 0.35 ? LandRockZone.Shoulder : LandRockZone.Lowland);
            }

            case CraftLandForm.Esker:
            {
                var spineY = 0.16 * Math.Sin(xr * Math.Tau * 1.1 + 0.5) + 0.04 * (nLow - 0.5);
                var d = Math.Abs(yr - spineY);
                var ridge = Math.Exp(-Math.Pow(d / 0.08, 2.0)) * Smoothstep(0.49, 0.32, Math.Abs(xr));
                var h = Clamp01(0.04 + ridge * (0.78 + 0.14 * nLow));
                return (h, ridge > 0.25 ? LandRockZone.Shoulder : LandRockZone.Lowland);
            }

            case CraftLandForm.Nunatak:
            {
                var glacier = 0.34 * Math.Pow(Math.Max(0, 1 - rn * rn * 0.65), 1.1);
                var peak = Math.Exp(-Math.Pow(rn / 0.34, 2.0)) * (0.55 + 0.45 * ridged);
                var h = Clamp01(glacier + peak);
                return (h, peak > 0.22 ? LandRockZone.Cliff : LandRockZone.GlacialIce);
            }

            case CraftLandForm.PyramidalPeak:
            {
                var theta = Math.Atan2(yr, xr);
                var cirques = 0.72 + 0.28 * Math.Abs(Math.Cos(2.0 * theta + 0.35 * (nLow - 0.5)));
                var horn = Math.Pow(Math.Max(0, 1 - rn), 0.78) * cirques;
                var h = Clamp01(horn * 0.88 + 0.12 * ridged * Math.Max(0, 1 - rn));
                return (h, h > 0.58 ? LandRockZone.GlacialIce : h > 0.24 ? LandRockZone.Cliff : LandRockZone.RockSlope);
            }

            case CraftLandForm.Arete:
            {
                var crestOffset = 0.07 * Math.Sin(xr * Math.PI * 2.4) + 0.03 * (nLow - 0.5);
                var d = Math.Abs(yr - crestOffset);
                var crest = Math.Exp(-d / 0.11) * Smoothstep(0.49, 0.24, Math.Abs(xr));
                var tooth = 0.82 + 0.18 * ridged;
                var h = Clamp01(crest * tooth);
                return (h, h > 0.42 ? LandRockZone.Cliff : h > 0.16 ? LandRockZone.RockSlope : LandRockZone.GlacialIce);
            }

            case CraftLandForm.Pingo:
            {
                var dome = Smoothstep(0.68, 0.0, rn);
                var crater = rn < 0.14 ? -0.22 * Smoothstep(0.14, 0.0, rn) : 0.0;
                var h = Clamp01(0.05 + 0.88 * Math.Pow(dome, 1.3) + crater + 0.03 * nFine);
                return (h, rn < 0.15 ? LandRockZone.RockSlope : h > 0.40 ? LandRockZone.Shoulder : LandRockZone.Lowland);
            }

            case CraftLandForm.Knoll:
            {
                (double Px, double Py, double Rad, double H)[] knolls =
                [
                    (-0.14, -0.06, 0.22, 0.88), (0.16, 0.08, 0.20, 0.82),
                    (-0.02, 0.20, 0.17, 0.68), (0.18, -0.18, 0.18, 0.72), (-0.22, 0.18, 0.16, 0.62)
                ];
                var h = 0.04;
                foreach (var k in knolls)
                {
                    var d = Dist(xr - k.Px, yr - k.Py) / k.Rad;
                    if (d < 1.0)
                    {
                        var bell = Math.Pow(Math.Cos(d * Math.PI * 0.5), 1.45);
                        h = Math.Max(h, 0.04 + k.H * bell);
                    }
                }
                return (Clamp01(h + 0.03 * nLow), LandRockZone.Lowland);
            }

            case CraftLandForm.Kuppe:
            {
                var bell = Math.Pow(Math.Max(0, Math.Cos(Math.Min(1, rn) * Math.PI * 0.5)), 1.55);
                var h = Clamp01(0.04 + 0.92 * bell + 0.04 * nLow);
                return (h, h > 0.65 ? LandRockZone.Shoulder : LandRockZone.Lowland);
            }

            case CraftLandForm.VolcanicPlug:
            {
                var neck = Math.Exp(-Math.Pow(rn / 0.17, 2.5)) * (0.86 + 0.14 * ridged);
                var apron = 0.26 * Math.Exp(-rn * 2.6);
                var h = Clamp01(Math.Max(neck, apron) + 0.03 * nFine);
                return (h, neck > 0.28 ? LandRockZone.Cliff : LandRockZone.RockSlope);
            }

            case CraftLandForm.Tuya:
            {
                var rm = rn + 0.04 * (nLow - 0.5);
                double h;
                LandRockZone zone;
                if (rm <= 0.26) { h = 0.95 + 0.03 * nFine; zone = LandRockZone.CapRock; }
                else if (rm <= 0.44) { h = Lerp(0.95, 0.24, Smoothstep(0.26, 0.44, rm)); zone = LandRockZone.Cliff; }
                else { h = 0.24 * Smoothstep(0.92, 0.44, rm); zone = LandRockZone.RockSlope; }
                return (Clamp01(h), zone);
            }

            case CraftLandForm.Dune:
            {
                var arc = xr - 0.24 * (yr * yr * 3.0) + 0.03 * Math.Sin(yr * 9.0);
                double dune;
                if (arc < 0) dune = Math.Exp(-Math.Pow(arc / 0.28, 2.0));
                else dune = Math.Max(0, 1.0 - arc / 0.11); // sharp 32deg slip face
                dune *= Smoothstep(0.49, 0.18, Math.Abs(yr));
                return (Clamp01(0.03 + 0.88 * dune + 0.03 * nFine), LandRockZone.Sand);
            }

            case CraftLandForm.Fell:
            {
                var upland = Math.Pow(Math.Max(0, 1 - rn * rn * 0.72), 1.15);
                var tors = Math.Max(0, nLow - 0.55) * 0.55;
                var h = Clamp01(upland * 0.68 + 0.22 * nLow + tors);
                return (h, tors > 0.11 ? LandRockZone.RockSlope : LandRockZone.Shoulder);
            }

            case CraftLandForm.Mound:
            {
                // Rounded bell / tumulus curve with soft foot transition (solves flat prism trapezoids)
                var t = Smoothstep(0.92, 0.0, rn);
                var bell = t * t * (3.0 - 2.0 * t);
                var h = Clamp01(0.02 + 0.94 * Math.Pow(bell, 0.85) + 0.02 * nLow * bell);
                return (h, LandRockZone.Lowland);
            }

            default:
                return (0, LandRockZone.Lowland);
        }
    }

    private static double Dist(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);
    private static double Elliptic(double dx, double dy, double a, double b) => Math.Sqrt((dx / a) * (dx / a) + (dy / b) * (dy / b));
    private static double Clamp01(double x) => Math.Clamp(x, 0.0, 1.0);
    private static double Lerp(double a, double b, double t) => a + (b - a) * t;
    private static double Smoothstep(double e0, double e1, double x)
    {
        var t = Math.Clamp((x - e0) / (e1 - e0), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    internal static double Fbm(double x, double y, int seed, int octaves)
    {
        double sum = 0, amp = 0.5, freq = 1, norm = 0;
        for (var i = 0; i < octaves; i++)
        {
            sum += amp * ValueNoise(x * freq, y * freq, seed + i * 101);
            norm += amp;
            amp *= 0.5;
            freq *= 2.07;
        }
        return sum / Math.Max(1e-9, norm);
    }

    internal static double RidgedFbm(double x, double y, int seed, int octaves)
    {
        double sum = 0, amp = 0.5, freq = 1, norm = 0;
        for (var i = 0; i < octaves; i++)
        {
            var n = 1.0 - Math.Abs(ValueNoise(x * freq, y * freq, seed + i * 131) * 2.0 - 1.0);
            sum += amp * n * n;
            norm += amp;
            amp *= 0.5;
            freq *= 2.13;
        }
        return sum / Math.Max(1e-9, norm);
    }

    private static double ValueNoise(double x, double y, int seed)
    {
        var ix = (int)Math.Floor(x);
        var iy = (int)Math.Floor(y);
        var fx = x - ix;
        var fy = y - iy;
        var ux = fx * fx * (3 - 2 * fx);
        var uy = fy * fy * (3 - 2 * fy);
        double Hash(int hx, int hy)
        {
            var h = unchecked((uint)(hx * 374761393 + hy * 668265263 + seed * 1442695041));
            h = (h ^ (h >> 13)) * 1274126177u;
            return ((h ^ (h >> 16)) & 0xFFFFFF) / (double)0x1000000;
        }
        var a = Hash(ix, iy);
        var b = Hash(ix + 1, iy);
        var c = Hash(ix, iy + 1);
        var d = Hash(ix + 1, iy + 1);
        return Lerp(Lerp(a, b, ux), Lerp(c, d, ux), uy);
    }
}
