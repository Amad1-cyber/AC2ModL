namespace MODAC2.WorldCraft;

/// <summary>
/// Continent-scale terrain refinement and 5 m (subdiv = 4) geological sculpture shared between Remaster and tests:
/// keeps buildings, roads, shorelines, and cave mouths pinned while rounding angular prism mounds (such as Cragstone) into
/// natural hills/mounts and adding biome-coherent geological rock relief across hills and mountains with exact block-seam continuity.
/// </summary>
public static class TerrainGeology
{
    public const int Version = 1;

    public const byte PinHard = 1;
    public const byte NearStructure = 2;
    public const byte HasRoad = 4;

    public readonly record struct StructurePin(double WorldX, double WorldY, double WorldZ, double Radius, double Tolerance);

    public readonly record struct Stats(int Blocks, int MoundsSmoothed, int PinnedVertices, int SculptedVertices, float MaxShiftMetres);

    public static byte[] ClassifyPins(
        float[] z10,
        uint[] cellInfo10,
        int blocksX,
        int blocksY,
        IReadOnlyList<StructurePin> structures,
        IReadOnlySet<(int Bx, int By)>? openEnvBlocks = null)
    {
        var sideX = blocksX * 16 + 1;
        var sideY = blocksY * 16 + 1;
        var pin = new byte[sideX * sideY];

        void Mark(int ix, int iy, byte bits)
        {
            if ((uint)ix < (uint)sideX && (uint)iy < (uint)sideY)
                pin[ix * sideY + iy] |= bits;
        }

        // Grid bounds, roads, shorelines, cave mouths (0x1E), and exterior dungeon courtyard blocks.
        for (var ix = 0; ix < sideX; ix++)
            for (var iy = 0; iy < sideY; iy++)
            {
                var idx = ix * sideY + iy;
                if (ix == 0 || iy == 0 || ix == sideX - 1 || iy == sideY - 1)
                    pin[idx] |= PinHard;

                var ci = cellInfo10[idx];
                var road = (ci >> 8) & 3;
                var surf = (ci >> 2) & 0x3F;
                if (road != 0)
                    pin[idx] |= PinHard | HasRoad | NearStructure;

                if (surf == 30) // CaveMouth (0x1E)
                {
                    for (var dx = -2; dx <= 2; dx++)
                        for (var dy = -2; dy <= 2; dy++)
                            Mark(ix + dx, iy + dy, PinHard | NearStructure);
                }

                if (z10[idx] <= 0.5f)
                {
                    for (var dx = -1; dx <= 1; dx++)
                        for (var dy = -1; dy <= 1; dy++)
                            Mark(ix + dx, iy + dy, PinHard);
                }
            }

        if (openEnvBlocks is not null)
        {
            foreach (var (bx, by) in openEnvBlocks)
            {
                if ((uint)bx >= (uint)blocksX || (uint)by >= (uint)blocksY) continue;
                var x0 = bx * 16;
                var y0 = by * 16;
                for (var c = 0; c <= 16; c++)
                    for (var r = 0; r <= 16; r++)
                        Mark(x0 + c, y0 + r, PinHard | NearStructure);
            }
        }

        foreach (var s in structures)
        {
            var pad = s.Radius + 10.0;
            var minX = Math.Max(0, (int)Math.Ceiling((s.WorldX - pad) / 10.0));
            var maxX = Math.Min(sideX - 1, (int)Math.Floor((s.WorldX + pad) / 10.0));
            var minY = Math.Max(0, (int)Math.Ceiling((s.WorldY - pad) / 10.0));
            var maxY = Math.Min(sideY - 1, (int)Math.Floor((s.WorldY + pad) / 10.0));
            var rSq = s.Radius * s.Radius;
            var padSq = pad * pad;
            for (var ix = minX; ix <= maxX; ix++)
                for (var iy = minY; iy <= maxY; iy++)
                {
                    var dx = ix * 10.0 - s.WorldX;
                    var dy = iy * 10.0 - s.WorldY;
                    var dSq = dx * dx + dy * dy;
                    if (dSq > padSq) continue;
                    var idx = ix * sideY + iy;
                    pin[idx] |= NearStructure;
                    if (dSq <= rSq && Math.Abs(z10[idx] - s.WorldZ) <= s.Tolerance)
                        pin[idx] |= PinHard;
                }
        }

        return pin;
    }

    /// <summary>
    /// Rounds harsh angular mounds and single-cell prism steps while preserving flat plateaus, hill summits (Taubin λ/μ),
    /// and every pinned foundation/road/shoreline vertex.
    /// </summary>
    public static float[] SmoothMounds(float[] z10, byte[] pin, int blocksX, int blocksY, out int smoothedCount, out float maxShift)
    {
        var sideX = blocksX * 16 + 1;
        var sideY = blocksY * 16 + 1;
        var cur = (float[])z10.Clone();
        var next = new float[cur.Length];
        Array.Copy(cur, next, cur.Length);

        // Curvature-selective Taubin λ/μ schedule + gentle final mound corner rounding.
        ReadOnlySpan<float> factors = [0.54f, -0.24f, 0.48f, -0.18f, 0.38f];
        for (var pass = 0; pass < factors.Length; pass++)
        {
            var lambda = factors[pass];
            for (var ix = 1; ix < sideX - 1; ix++)
            {
                var row = ix * sideY;
                for (var iy = 1; iy < sideY - 1; iy++)
                {
                    var idx = row + iy;
                    var p = pin[idx];
                    if ((p & PinHard) != 0)
                    {
                        next[idx] = cur[idx];
                        continue;
                    }

                    var c = cur[idx];
                    float n = cur[idx + 1], s = cur[idx - 1], e = cur[idx + sideY], w = cur[idx - sideY];
                    float ne = cur[idx + sideY + 1], nw = cur[idx - sideY + 1], se = cur[idx + sideY - 1], sw = cur[idx - sideY - 1];

                    var stepMax = MathF.Max(MathF.Max(MathF.Abs(n - c), MathF.Abs(s - c)), MathF.Max(MathF.Abs(e - c), MathF.Abs(w - c)));
                    stepMax = MathF.Max(stepMax, MathF.Max(MathF.Max(MathF.Abs(ne - c), MathF.Abs(nw - c)), MathF.Max(MathF.Abs(se - c), MathF.Abs(sw - c))));
                    if (stepMax < 2.2f)
                    {
                        next[idx] = c;
                        continue;
                    }

                    var avg = (2f * (n + s + e + w) + (ne + nw + se + sw)) / 12f;
                    var strength = Math.Clamp((stepMax - 2.2f) / 10.0f, 0f, 1f);
                    var candidate = c + lambda * strength * (avg - c);

                    // Keep within neighbor local range and clamp max shift from raw baseline.
                    var lo = MathF.Min(MathF.Min(MathF.Min(n, s), MathF.Min(e, w)), MathF.Min(MathF.Min(ne, nw), MathF.Min(se, sw)));
                    var hi = MathF.Max(MathF.Max(MathF.Max(n, s), MathF.Max(e, w)), MathF.Max(MathF.Max(ne, nw), MathF.Max(se, sw)));
                    candidate = Math.Clamp(candidate, MathF.Min(lo, c), MathF.Max(hi, c));

                    var maxDelta = (p & NearStructure) != 0 ? 4.5f : MathF.Min(10.0f, stepMax * 0.55f);
                    var orig = z10[idx];
                    next[idx] = Math.Clamp(candidate, orig - maxDelta, orig + maxDelta);
                }
            }
            Array.Copy(next, cur, cur.Length);
        }

        smoothedCount = 0;
        maxShift = 0f;
        for (var i = 0; i < cur.Length; i++)
        {
            var diff = MathF.Abs(cur[i] - z10[i]);
            if (diff > 0.25f) smoothedCount++;
            if (diff > maxShift) maxShift = diff;
        }
        return cur;
    }

    /// <summary>
    /// Evaluates one deterministic 5 m height and packed cellInfo at global 5 m coordinates (gx, gy), ensuring zero seam mismatch
    /// across adjacent landblock borders.
    /// </summary>
    public static (byte HeightIndex, uint CellInfo, bool Sculpted) Evaluate5m(
        float[] zSmooth,
        float[] z10,
        byte[] pin,
        uint[] cellInfo10,
        float[] heightTable,
        int blocksX,
        int blocksY,
        int gx,
        int gy)
    {
        var maxX = blocksX * 16;
        var maxY = blocksY * 16;
        var sideY = maxY + 1;
        var ix = Math.Clamp(gx >> 1, 0, maxX);
        var iy = Math.Clamp(gy >> 1, 0, maxY);
        var rx = gx & 1;
        var ry = gy & 1;

        float Zs(int x, int y) => zSmooth[Math.Clamp(x, 0, maxX) * sideY + Math.Clamp(y, 0, maxY)];
        byte PinAt(int x, int y) => pin[Math.Clamp(x, 0, maxX) * sideY + Math.Clamp(y, 0, maxY)];

        float BSplineX(int x, int y)
        {
            if ((PinAt(x, y) & PinHard) != 0 && (PinAt(x + 1, y) & PinHard) != 0)
                return 0.5f * (Zs(x, y) + Zs(x + 1, y));
            return (Zs(x - 1, y) + 7f * Zs(x, y) + 7f * Zs(x + 1, y) + Zs(x + 2, y)) / 16f;
        }

        float BSplineY(int x, int y)
        {
            if ((PinAt(x, y) & PinHard) != 0 && (PinAt(x, y + 1) & PinHard) != 0)
                return 0.5f * (Zs(x, y) + Zs(x, y + 1));
            return (Zs(x, y - 1) + 7f * Zs(x, y) + 7f * Zs(x, y + 1) + Zs(x, y + 2)) / 16f;
        }

        float hBase;
        if (rx == 0 && ry == 0)
        {
            hBase = (PinAt(ix, iy) & PinHard) != 0 ? z10[ix * sideY + iy] : Zs(ix, iy);
        }
        else if (rx == 1 && ry == 0)
        {
            hBase = BSplineX(ix, iy);
        }
        else if (rx == 0 && ry == 1)
        {
            hBase = BSplineY(ix, iy);
        }
        else
        {
            var p00 = (PinAt(ix, iy) & PinHard) != 0;
            var p10 = (PinAt(ix + 1, iy) & PinHard) != 0;
            var p01 = (PinAt(ix, iy + 1) & PinHard) != 0;
            var p11 = (PinAt(ix + 1, iy + 1) & PinHard) != 0;
            if (p00 && p10 && p01 && p11)
            {
                hBase = 0.25f * (Zs(ix, iy) + Zs(ix + 1, iy) + Zs(ix, iy + 1) + Zs(ix + 1, iy + 1));
            }
            else
            {
                var r0 = BSplineX(ix, iy - 1);
                var r1 = BSplineX(ix, iy);
                var r2 = BSplineX(ix, iy + 1);
                var r3 = BSplineX(ix, iy + 2);
                hBase = (r0 + 7f * r1 + 7f * r2 + r3) / 16f;
            }
        }

        // Determine protection mask around this 5 m vertex.
        byte combinedPin = 0;
        for (var ox = 0; ox <= rx; ox++)
            for (var oy = 0; oy <= ry; oy++)
                combinedPin |= PinAt(ix + ox, iy + oy);

        var sculpted = false;
        var hFinal = hBase;
        if ((combinedPin & (PinHard | HasRoad)) == 0 && hBase > 1.5f)
        {
            var dzdx = (Zs(ix + 1, iy) - Zs(ix - 1, iy)) / 20f;
            var dzdy = (Zs(ix, iy + 1) - Zs(ix, iy - 1)) / 20f;
            var slopeMag = MathF.Sqrt(dzdx * dzdx + dzdy * dzdy);
            var relief = MathF.Max(
                MathF.Max(MathF.Abs(Zs(ix + 1, iy) - Zs(ix - 1, iy)), MathF.Abs(Zs(ix, iy + 1) - Zs(ix, iy - 1))),
                MathF.Max(MathF.Abs(Zs(ix + 1, iy + 1) - Zs(ix - 1, iy - 1)), MathF.Abs(Zs(ix + 1, iy - 1) - Zs(ix - 1, iy + 1)))) * 0.5f;

            var slopeFade = Math.Clamp((slopeMag - 0.14f) / 0.45f, 0f, 1f) * Math.Clamp((relief - 2.5f) / 10.0f, 0f, 1f);
            if (slopeFade > 0.01f)
            {
                var structureScale = (combinedPin & NearStructure) != 0 ? 0.25 : 1.0;
                var surfType = (byte)((cellInfo10[ix * sideY + iy] >> 2) & 0x3F);
                var delta = SampleGeologicalRelief(gx * 5.0, gy * 5.0, hBase, surfType, dzdx, dzdy, slopeMag);
                hFinal = Math.Max(0.5f, hBase + (float)(delta * slopeFade * structureScale));
                if (MathF.Abs(hFinal - hBase) > 0.15f) sculpted = true;
            }
        }

        var ci = ResolveCellInfo5m(cellInfo10, maxX, maxY, sideY, ix, iy, rx, ry);
        return (ClosestHeight(heightTable, hFinal), ci, sculpted);
    }

    private static double SampleGeologicalRelief(double wx, double wy, float elevation, byte surf, float dzdx, float dzdy, float slopeMag)
    {
        // High alpine snow / glacial horn, arête, and nunatak crags.
        if (surf is 16 or 24 || elevation >= 230f)
        {
            var horn = (LandFormations.RidgedFbm(wx * 0.026, wy * 0.026, 701, 3) - 0.35) * 4.2;
            var rock = LandFormations.Fbm(wx * 0.06, wy * 0.06, 709, 2) * 1.4;
            return horn + rock;
        }

        // Cold slate / granite ranges: Fold mountains, Cuesta & Hogback strata ribs aligned along strike.
        if (surf is 4 or 11 or 12 or 17 or 44 or 48)
        {
            var inv = 1.0 / Math.Max(0.05f, slopeMag);
            var strike = (wx * -dzdy + wy * dzdx) * inv;
            var fold = Math.Sin(strike * 0.14 + LandFormations.Fbm(wx * 0.02, wy * 0.02, 719, 2) * 3.0) * 1.4;
            var crags = (LandFormations.RidgedFbm(wx * 0.03, wy * 0.03, 727, 3) - 0.30) * 2.6;
            return fold + crags;
        }

        // Sandy dunes vs Mesa / Butte / Tepui sandstone benches.
        if (surf is 6 or 21 or 23 or 33 or 35 or 38 or 47 or 51)
        {
            if (surf is 21 or 38 && slopeMag < 0.55f)
            {
                var phase = (wx * 0.72 + wy * 0.69) * 0.065 + LandFormations.Fbm(wx * 0.022, wy * 0.022, 731, 2) * 2.4;
                var crest = Math.Sin(phase) + 0.35 * Math.Sin(phase * 2.0 - 0.6);
                return crest * 1.6;
            }
            var bench = Math.Sin(elevation * 0.42) * 1.1;
            var gully = (LandFormations.RidgedFbm(wx * 0.032, wy * 0.032, 733, 2) - 0.4) * 1.9;
            return bench + gully;
        }

        // Volcanic / basalt / fault-block / dome highlands.
        if (surf is 2 or 32 or 34 or 40 or 41 or 42)
        {
            var ribs = (LandFormations.RidgedFbm(wx * 0.032, wy * 0.032, 743, 3) - 0.32) * 2.8;
            var undulation = LandFormations.Fbm(wx * 0.068, wy * 0.068, 751, 2) * 1.1;
            return ribs + undulation;
        }

        // Temperate grass / savannah / forest hills: smooth Kuppe / Knoll / Fell / Drumlin contours.
        return LandFormations.Fbm(wx * 0.034, wy * 0.034, 761, 3) * 2.0 +
               LandFormations.Fbm(wx * 0.075, wy * 0.075, 773, 2) * 0.6;
    }

    private static uint ResolveCellInfo5m(uint[] cellInfo10, int maxX, int maxY, int sideY, int ix, int iy, int rx, int ry)
    {
        uint At(int x, int y) => cellInfo10[Math.Clamp(x, 0, maxX) * sideY + Math.Clamp(y, 0, maxY)];
        var baseInfo = At(ix, iy);
        var road = (baseInfo >> 8) & 3u;
        if (rx == 1 && ry == 0)
        {
            var rE = (At(ix + 1, iy) >> 8) & 3u;
            road = road != 0 && rE != 0 ? road : 0u;
        }
        else if (rx == 0 && ry == 1)
        {
            var rN = (At(ix, iy + 1) >> 8) & 3u;
            road = road != 0 && rN != 0 ? road : 0u;
        }
        else if (rx == 1 && ry == 1)
        {
            var r10 = (At(ix + 1, iy) >> 8) & 3u;
            var r01 = (At(ix, iy + 1) >> 8) & 3u;
            var r11 = (At(ix + 1, iy + 1) >> 8) & 3u;
            var diagRoad = road != 0 && r11 != 0 ? road : r10 != 0 && r01 != 0 ? r10 : 0u;
            road = diagRoad;
        }

        return (baseInfo & ~0x300u) | (road << 8);
    }

    public static byte ClosestHeight(float[] heightTable, float metres)
    {
        var lo = 0;
        var hi = heightTable.Length - 1;
        while (hi - lo > 1)
        {
            var mid = (lo + hi) >> 1;
            if (heightTable[mid] <= metres) lo = mid; else hi = mid;
        }
        return MathF.Abs(heightTable[lo] - metres) <= MathF.Abs(heightTable[hi] - metres) ? (byte)lo : (byte)hi;
    }

    /// <summary>Packs a CLandBlockData DAT record matching AC2's exact 4-byte-aligned binary format (subdiv = 2 -> 1468 B, subdiv = 4 -> 5468 B).</summary>
    public static byte[] PackLandBlockData(uint did, uint lbiDid, uint pathmapDid, byte[] heights, uint[] cellInfos)
    {
        var count = heights.Length;
        using var ms = new MemoryStream(16 + count + 4 + count * 4 + 4);
        using var w = new BinaryWriter(ms);
        w.Write(did);
        w.Write(lbiDid);
        w.Write(pathmapDid);
        w.Write(count);
        w.Write(heights);
        w.Write(count);
        foreach (var ci in cellInfos) w.Write(ci);
        while ((ms.Position & 3) != 0) w.Write((byte)0);
        return ms.ToArray();
    }
}
