using System.Diagnostics;
using System.Text.Json;
using AC2RE.Definitions;
using MODAC2.WorldCraft;

namespace WorldCraft3;

/// <summary>
/// The climate of a Legions client (World Craft 3's own port of World Craft 1's climate edit; nothing is shared with it): the fog, light, rain and wind
/// the Climate tab authors are written into the native sky records of a client's portal.dat (the 0x1A...... day records, which the Legions archive holds in the
/// same layout as Fallen Kings'). The installed Legions game and the world's own data are never edited: this works on a COPY of the Legions client that
/// World Craft 3 makes (Clients\Legions under its folder), keeps the archive as it was in portal.before-climate.backup, and checks every record read back
/// before it replaces portal.dat. Setting OverrideSky off and applying again puts the original skies back.
/// </summary>
internal static class ClimateApply
{
    public const string Baseline = "portal.before-climate.backup";

    /// <summary>The folder of World Craft 3's Legions client copy.</summary>
    public static string CopyFolder => Path.Combine(CraftWorld.ClientCopiesRoot, "Legions");
    public static bool CopyExists => CraftWorld.IsGameFolder(CopyFolder) && File.Exists(Path.Combine(CopyFolder, "ac2client.exe"));

    /// <summary>The sky records with the climate written into them (empty when the climate does not override the sky).</summary>
    internal static Dictionary<uint, byte[]> Records(DatReader dat, CraftClimate climate)
    {
        var edits = new Dictionary<uint, byte[]>();
        foreach (var id in dat.dids.Where(d => d.id >> 24 == 0x1A))
        {
            var raw = dat.readFileBytes(id);
            using var r = new AC2Reader(new MemoryStream(raw));
            var day = new CDayDesc(r);
            if (day.did != id || r.BaseStream.Position != raw.Length) throw new InvalidDataException($"Unknown native sky layout: {id.id:X8}");
            if (!climate.OverrideSky) continue;
            var updated = (byte[])raw.Clone(); r.BaseStream.Position = 8;
            var count = r.ReadUInt32();
            for (var i = 0; i < count; i++)
            {
                var at = (int)r.BaseStream.Position; _ = new CDayDesc.SkyTimeOfDay(r); var end = (int)r.BaseStream.Position;
                void Float(int offset, float value) => BitConverter.GetBytes(value).CopyTo(updated, offset);
                Float(at + 4, climate.FogNear); Float(at + 8, climate.FogFar);
                var rgb = Convert.ToUInt32(climate.FogColor, 16);
                updated[at + 16] = (byte)(rgb >> 16); updated[at + 17] = (byte)(rgb >> 8); updated[at + 18] = (byte)rgb;
                Float(at + 20, climate.DirectBrightness); Float(at + 36, climate.AmbientBrightness);
                Float(end - 12, climate.RainAmount); Float(end - 8, climate.WindX); Float(end - 4, climate.WindY);
            }
            using var readback = new AC2Reader(new MemoryStream(updated)); var check = new CDayDesc(readback);
            if (check.hours.Count != day.hours.Count || check.objects.Count != day.objects.Count || check.hours.Any(h =>
                h.fogMinDist != climate.FogNear || h.fogMaxDist != climate.FogFar || h.rainAmount != climate.RainAmount ||
                h.directBrightness != climate.DirectBrightness || h.ambientBrightness != climate.AmbientBrightness ||
                h.rainWindX != climate.WindX || h.rainWindY != climate.WindY)) throw new InvalidDataException("Climate record read-back failed.");
            edits[id.id] = updated;
        }
        if (climate.OverrideSky && edits.Count == 0) throw new InvalidDataException("No native sky records found.");
        return edits;
    }

    /// <summary>Why this folder may not be edited (the installed game, the world's own data), or null.</summary>
    public static string? Refusal(string folder)
    {
        string Norm(string p) => Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar);
        var target = Norm(folder);
        if (target.Equals(Norm(CraftWorld.LegionsInstall()), StringComparison.OrdinalIgnoreCase))
            return "That is the installed Legions game. World Craft 3 edits a copy of it, never the installed game.";
        if (target.Equals(Norm(Path.Combine(CraftWorld.LegionsWorldFolder, "dats")), StringComparison.OrdinalIgnoreCase))
            return "That is the Legions world's own data (its server reads it). The climate and the land are the game's own: use a client copy.";
        if (!CraftWorld.IsGameFolder(folder)) return "The folder has no portal.dat and cell_1.dat.";
        return null;
    }

    /// <summary>Whether a game client is running from this folder (its archives are then open and cannot be replaced).</summary>
    internal static bool ClientRunningFrom(string folder)
    {
        foreach (var process in Process.GetProcessesByName("ac2client"))
        {
            using (process)
            {
                try { if (Path.GetDirectoryName(process.MainModule?.FileName)?.Equals(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) == true) return true; }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }
        return false;
    }

    /// <summary>Copies the installed Legions client (all of it: the archives, the program and its folders) to World Craft 3's own folder. Returns the folder.</summary>
    public static async Task<string> MakeCopyAsync(IProgress<string> say, CancellationToken cancel)
    {
        var source = CraftWorld.LegionsInstall();
        if (!CraftWorld.IsGameFolder(source) || !File.Exists(Path.Combine(source, "ac2client.exe")))
            throw new IOException($"The installed Legions game was not found ({source}). Install it with AC2ModL first.");
        var target = CopyFolder;
        if (CopyExists) return target;
        var files = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).ToList();
        var total = files.Sum(f => new FileInfo(f).Length);
        var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(target))!).AvailableFreeSpace;
        if (free < total + (1L << 30)) throw new IOException($"The copy needs about {(total >> 30) + 1} GB free (the Legions client is {(total >> 20):N0} MB); this drive has {(free >> 30)} GB.");
        var staging = target + ".copying";
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        long done = 0;
        await Task.Run(() =>
        {
            foreach (var file in files)
            {
                cancel.ThrowIfCancellationRequested();
                var destination = Path.Combine(staging, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination, true);
                File.SetAttributes(destination, FileAttributes.Normal);
                done += new FileInfo(file).Length;
                say.Report($"Copying the Legions client: {(double)done / total:P0} ({done >> 20:N0} of {total >> 20:N0} MB)…");
            }
        }, cancel);
        Directory.Move(staging, target);
        File.WriteAllText(Path.Combine(target, "world-craft-3-copy.txt"), $"A copy of {source} made by World Craft 3 on {DateTime.Now:yyyy-MM-dd HH:mm}. Climate and land edits go here; the installed game is untouched.\n");
        return target;
    }

    /// <summary>Writes the climate of <paramref name="craftFile"/>'s document into the client copy's portal.dat. Returns what was done.</summary>
    public static string Apply(string folder, string craftFile)
    {
        if (Refusal(folder) is { } why) throw new IOException(why);
        if (ClientRunningFrom(folder)) throw new IOException("Close the Legions game that runs from this copy first (its archives are open), then apply again.");
        var settings = CraftDocument.Load(craftFile);
        var archive = Path.Combine(folder, "portal.dat");
        var baseline = Path.Combine(folder, Baseline);
        var temporary = Path.Combine(folder, "portal.climate.tmp");
        if (!File.Exists(baseline)) { File.Copy(archive, baseline + ".tmp", true); File.Move(baseline + ".tmp", baseline); }
        Dictionary<uint, byte[]> edits;
        try
        {
            using var source = new DatReader(baseline);
            edits = Records(source, settings.Climate);
            // Dynamic weather: its days made from the clear day as the climate leaves it, and the sky list's weights.
            var c = settings.Climate;
            if (c.DynamicWeather)
                foreach (var (id, bytes) in LegionsWeather.Records(source, new LegionsWeather.Weights(c.WeatherClear, c.WeatherShower, c.WeatherHeavyRain, c.WeatherMist, c.WeatherDrizzle, c.WeatherStorm),
                             edits.GetValueOrDefault(LegionsWeather.ClearDay)))
                    edits[id] = bytes;
            using (var writer = new NativeDatWriter(temporary, source))
            {
                foreach (var id in source.dids.OrderBy(d => d.id)) writer.Add(id.id, edits.GetValueOrDefault(id.id) ?? source.readFileBytes(id), source.getEntry(id).date);
                foreach (var (id, bytes) in edits.Where(e => !source.contains(new DataId(e.Key))).OrderBy(e => e.Key)) writer.Add(id, bytes, 0);
                writer.Complete();
            }
            using var verify = new DatReader(temporary);
            var expected = source.dids.Select(d => d.id).Concat(edits.Keys).ToHashSet();
            if (!expected.SetEquals(verify.dids.Select(d => d.id))) throw new InvalidDataException("The climate archive lost records.");
            foreach (var id in expected)
                if (!verify.readFileBytes(new DataId(id)).SequenceEqual(edits.GetValueOrDefault(id) ?? source.readFileBytes(new DataId(id))))
                    throw new InvalidDataException("The climate archive failed its read-back check.");
        }
        catch { if (File.Exists(temporary)) File.Delete(temporary); throw; }
        File.Move(temporary, archive, true);
        File.WriteAllText(Path.Combine(folder, "world-craft-3-climate.json"), JsonSerializer.Serialize(new { applied = DateTime.UtcNow, overrideSky = settings.Climate.OverrideSky, skyRecords = edits.Count, climate = settings.Climate }, CraftDocument.Json));
        var weather = settings.Climate.DynamicWeather ? " Dynamic weather is on: the sky list now names " + string.Join(", ", new LegionsWeather.Weights(settings.Climate.WeatherClear, settings.Climate.WeatherShower, settings.Climate.WeatherHeavyRain,
            settings.Climate.WeatherMist, settings.Climate.WeatherDrizzle, settings.Climate.WeatherStorm).Days().Select(d => $"{LegionsWeather.Name(d.Day)} {d.Weight:0.#}")) + "." : "";
        return (settings.Climate.OverrideSky || settings.Climate.DynamicWeather
            ? $"Climate applied: {edits.Count} native sky records written to {folder}; every other record kept.{weather} Play with this copy (set AC2ModL's game folder to it) and restart the game."
            : $"The original skies are back in {folder} (the climate overrides nothing).");
    }
}
