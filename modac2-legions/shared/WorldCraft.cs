using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MODAC2.WorldCraft;

public sealed class CraftPoint
{
    public string Cell { get; set; } = "75B90031";
    public float X { get; set; } = 135;
    public float Y { get; set; } = 15;
    public float Z { get; set; } = 126.5f;
    public byte Heading { get; set; }
    [Browsable(false)] public uint CellId => uint.Parse(Cell.Replace("0x", "", StringComparison.OrdinalIgnoreCase), NumberStyles.HexNumber);
    public void Validate()
    {
        var cell = CellId;
        if ((cell & 0xFFFF) == 0 || !float.IsFinite(X) || !float.IsFinite(Y) || !float.IsFinite(Z) || Math.Abs(X) > 10000 || Math.Abs(Y) > 10000 || Math.Abs(Z) > 10000)
            throw new InvalidDataException("Choose a real cell and finite coordinates within 10,000 metres.");
        if ((cell & 0xFFFF) <= 64 && (X < 0 || X >= 160 || Y < 0 || Y >= 160))
            throw new InvalidDataException("Outdoor X and Y must be within their 160-metre landblock.");
    }
    public override string ToString() => $"{Cell}: {X:0.00}, {Y:0.00}, {Z:0.00}";
}

public sealed class CraftActor
{
    [Category("Identity"), ReadOnly(true)] public string Id { get; set; } = "";
    [Category("Identity"), ReadOnly(true)] public string TemplateId { get; set; } = "";
    [Category("Identity"), ReadOnly(true)] public string Kind { get; set; } = "Prop";
    [Category("Identity")] public string Name { get; set; } = "";
    [Category("Placement")] public string Cell { get; set; } = "75B90031";
    [Category("Placement")] public float X { get; set; }
    [Category("Placement")] public float Y { get; set; }
    [Category("Placement")] public float Z { get; set; }
    [Category("Placement")] public byte Heading { get; set; }
    [Category("Placement")] public float Scale { get; set; } = 1;
    [Category("State")] public bool Enabled { get; set; } = true;
    [Category("Combat")] public uint Level { get; set; } = 1;
    [Category("Combat")] public uint Health { get; set; } = 100;
    [Category("Combat")] public uint Damage { get; set; } = 5;
    [Category("Combat")] public uint Experience { get; set; } = 10;
    [Category("Enemy AI"), Description("Metres within which it attacks a player on sight. 0 is passive: it only fights back.")]
    public float Perception { get; set; }
    [Category("Enemy AI"), Description("Tether radius: metres from its spawn point beyond which it gives up a chase and walks home.")]
    public float Leash { get; set; }
    [Category("Enemy AI"), Description("Seconds before a defeated creature returns at its spawn point. 0 keeps the world's rule (30 s; a dungeon warden 10 minutes).")]
    public float RespawnSeconds { get; set; }
    [Category("NPC"), Description("What examining it says.")] public string Description { get; set; } = "";
    [Category("NPC"), Description("Its conversation pages, one per line, read in turn when a player talks to it. Empty keeps its own.")]
    public List<string> Lines { get; set; } = new();
    [Category("Portal"), Description("Destination as cell X Y Z heading. Leave empty to use the portal template's route.")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CraftPoint? PortalDestination { get; set; }
    [Browsable(false), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<CraftStockOffer>? MerchantStock { get; set; }
    [Browsable(false), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public CraftPlacementRole Role { get; set; }
    [Browsable(false), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<uint>? Loot { get; set; }
    [Browsable(false), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ChestTemplate { get; set; }
    [Browsable(false)] public CraftPoint Point => new() { Cell = Cell, X = X, Y = Y, Z = Z, Heading = Heading };
    public void Validate()
    {
        _ = ParseId(Id); _ = ParseId(TemplateId); Point.Validate();
        if (Name.Length is < 1 or > 120 || Description.Length > 4000 || !float.IsFinite(Scale) || Scale is < .1f or > 10 ||
            Level > 150 || Health is < 1 or > 10000000 || Damage > 1000000 || Experience > 10000000 ||
            !float.IsFinite(Perception) || !float.IsFinite(Leash) || Perception is < 0 or > 500 || Leash is < 0 or > 2000 ||
            !float.IsFinite(RespawnSeconds) || RespawnSeconds is < 0 or > 86400)
            throw new InvalidDataException($"Invalid name, scale or combat values for {Name}.");
        Lines ??= new();
        if (Lines.Count > 40 || Lines.Any(l => l is null || l.Length is < 1 or > 1000 || l.Any(char.IsControl)))
            throw new InvalidDataException($"{Name}: up to 40 conversation pages of 1 to 1,000 characters, without control characters.");
        if (PortalDestination is not null)
        {
            if (Kind != "Portal") throw new InvalidDataException($"{Name} is not a portal.");
            PortalDestination.Validate();
        }
        if (MerchantStock is not null)
        {
            if (Kind != "NPC") throw new InvalidDataException($"{Name} is not an NPC.");
            CraftStockOffer.Validate(MerchantStock);
        }
        if (Role != CraftPlacementRole.Inherit && (Role != CraftPlacementRole.Chest && ParseId(Id) == ParseId(TemplateId) || Role switch
            {
                CraftPlacementRole.Person => Kind != "NPC",
                CraftPlacementRole.Sign => Kind != "Prop" || string.IsNullOrWhiteSpace(Description) || Description.Length > 500 || Description.Any(char.IsControl),
                CraftPlacementRole.GroundItem => Kind != "Item" || ParseId(TemplateId) is 0 or > uint.MaxValue,
                CraftPlacementRole.Chest => Kind != "Prop" || Loot is null,
                _ => true
            })) throw new InvalidDataException("Choose a compatible template for the person, sign, item or chest.");
        if (Loot is { } loot && (loot.Count > 8 || loot.Contains(0) || Kind != "Enemy" && Role != CraftPlacementRole.Chest))
            throw new InvalidDataException("A creature or authored chest can have up to eight chosen loot items.");
    }
    public static ulong ParseId(string value) => ulong.Parse(value.Replace("0x", "", StringComparison.OrdinalIgnoreCase), NumberStyles.HexNumber);
    public override string ToString() => Name;
}

public enum CraftPlacementRole { Inherit, Person, Sign, GroundItem, Chest }

public sealed record CraftStockOffer(uint Definition, uint Price, uint? Quantity)
{
    public static void Validate(IReadOnlyList<CraftStockOffer> stock)
    {
        if (stock.Count > 200 || stock.Any(s => s is null || s.Definition == 0 ||
            s.Price is < 1 or > 1_000_000 || s.Quantity is 0 or > 1_000_000) ||
            stock.Select(s => s.Definition).Distinct().Count() != stock.Count)
            throw new InvalidDataException("Use up to 200 different items with prices and finite quantities from 1 to 1,000,000.");
    }
}

public sealed record CraftMerchantCatalog(Dictionary<uint, string> Items, Dictionary<string, List<CraftStockOffer>> TemplateStock,
    Dictionary<uint, CraftItemDetails>? Details = null);

public sealed record CraftItemDetails(uint Icon, uint Model, uint DamageLow, uint DamageHigh, int Armour, string[] Species, string Text);

public enum CraftRegionKind { Trigger, Safe, Conflict, Kill, Barrier }

public sealed class CraftRegion
{
    [Browsable(false)] public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "New region";
    public CraftRegionKind Kind { get; set; }
    [Description("Centre as cell X Y Z heading. Indoors the region applies only in the named room.")]
    public CraftPoint Centre { get; set; } = new();
    [Description("Half the east–west width in metres.")] public float HalfWidth { get; set; } = 5;
    [Description("Half the north–south depth in metres.")] public float HalfDepth { get; set; } = 5;
    [Description("Half the vertical height in metres.")] public float HalfHeight { get; set; } = 3;
    [Description("Chat shown on entering a Trigger.")] public string Message { get; set; } = "";

    public void Validate()
    {
        if (Centre is null || Id == Guid.Empty || !Enum.IsDefined(Kind) || string.IsNullOrWhiteSpace(Name) ||
            Name.Length > 80 || Name.Any(char.IsControl) || Message is null || Message.Length > 200 ||
            Message.Any(char.IsControl) || Kind == CraftRegionKind.Trigger && string.IsNullOrWhiteSpace(Message) ||
            !ValidSize(HalfWidth) || !ValidSize(HalfDepth) || !ValidSize(HalfHeight))
            throw new InvalidDataException("Regions need a name, valid dimensions from 0.25 to 320 metres, and a message for each trigger.");
        Centre.Validate();
    }

    private static bool ValidSize(float half) => half is >= .25f and <= 320;
    public override string ToString() => $"{Name} · {Kind}";
}

public sealed class CraftClimate
{
    [Description("Use the chosen hour when the server next starts. Native day/night continues at normal speed.")]
    public bool OverrideStartHour { get; set; }
    public double StartHour { get; set; } = 12;
    [Description("Enable authored native sky/fog/rain values when Apply climate to client is used.")]
    public bool OverrideSky { get; set; }
    public float FogNear { get; set; } = 80;
    public float FogFar { get; set; } = 500;
    public string FogColor { get; set; } = "A7B6C6";
    public float DirectBrightness { get; set; } = 1;
    public float AmbientBrightness { get; set; } = .5f;
    public float RainAmount { get; set; }
    public float WindX { get; set; }
    public float WindY { get; set; }
    // Dynamic weather: the days the game's own sky list chooses among, with their weights (World Craft 3 writes them into a Legions client copy).
    // The Legions list is a clear day (50), a shower day (25) and a heavy-rain day of seventeen keyframes that Fallen Kings does not have (25).
    [Category("Weather"), Description("Write weather days (morning mist, drizzle, storm) and these weights into the client copy's sky list when the climate is applied. Off: the Legions list (clear 50, shower 25, heavy rain 25).")]
    public bool DynamicWeather { get; set; }
    [Category("Weather"), Description("Weight of a clear day (0-1000).")] public float WeatherClear { get; set; } = 50;
    [Category("Weather"), Description("Weight of the midday shower day (0-1000).")] public float WeatherShower { get; set; } = 25;
    [Category("Weather"), Description("Weight of Legions' own heavy-rain day, the sky 1A000003 that has seventeen keyframes (0-1000).")] public float WeatherHeavyRain { get; set; } = 25;
    [Category("Weather"), Description("Weight of a day with morning mist (0-1000).")] public float WeatherMist { get; set; }
    [Category("Weather"), Description("Weight of a grey afternoon of drizzle (0-1000).")] public float WeatherDrizzle { get; set; }
    [Category("Weather"), Description("Weight of a midday storm: heavy wind-driven rain and dark fog (0-1000).")] public float WeatherStorm { get; set; }
    public void Validate()
    {
        if (!double.IsFinite(StartHour) || StartHour is < 0 or >= 24 || !float.IsFinite(FogNear) || !float.IsFinite(FogFar) ||
            FogNear < 0 || FogFar <= FogNear || FogFar > 5000 || FogColor.Length != 6 || !uint.TryParse(FogColor, NumberStyles.HexNumber, null, out _) ||
            !float.IsFinite(DirectBrightness) || DirectBrightness is < 0 or > 4 || !float.IsFinite(AmbientBrightness) || AmbientBrightness is < 0 or > 4 ||
            !float.IsFinite(RainAmount) || RainAmount is < 0 or > 1 || !float.IsFinite(WindX) || Math.Abs(WindX) > 100 || !float.IsFinite(WindY) || Math.Abs(WindY) > 100)
            throw new InvalidDataException("Invalid climate: hour 0-24, fog far greater than near, RGB hex colour, brightness 0-4 and rain 0-1 are required.");
        float[] weights = [WeatherClear, WeatherShower, WeatherHeavyRain, WeatherMist, WeatherDrizzle, WeatherStorm];
        if (weights.Any(w => !float.IsFinite(w) || w is < 0 or > 1000) || DynamicWeather && weights.Sum() <= 0)
            throw new InvalidDataException("Invalid weather: each weight is 0-1000, and with dynamic weather on at least one must be above 0.");
    }
}

/// <summary>One placement of a prefab, relative to where the prefab is put down (metres east, north and up).</summary>
public sealed class CraftPrefabPart
{
    public string TemplateId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "Prop";
    public float DX { get; set; }
    public float DY { get; set; }
    public float DZ { get; set; }
    public byte Heading { get; set; }
    public float Scale { get; set; } = 1;
    public uint Level { get; set; } = 1;
    public uint Health { get; set; } = 100;
    public uint Damage { get; set; } = 5;
    public uint Experience { get; set; } = 10;
    public float Perception { get; set; }
    public float Leash { get; set; }
    public float RespawnSeconds { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public CraftPlacementRole Role { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Lines { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<uint>? Loot { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CraftPoint? PortalDestination { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<CraftStockOffer>? MerchantStock { get; set; }
}

/// <summary>A reusable group of placements (World Craft 0.5.4): saved from a selection, put down anywhere.</summary>
public sealed class CraftPrefab
{
    public string Name { get; set; } = "";
    public List<CraftPrefabPart> Parts { get; set; } = new();
}

/// <summary>
/// The editor's own bookkeeping (World Craft 0.5.4): what is hidden or locked in the editor, named groups and prefabs. The server
/// ignores it; nothing here changes the world players see.
/// </summary>
public sealed class CraftEditorState
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CraftExtent? Extent { get; set; }
    public List<string> Hidden { get; set; } = new();
    public List<string> Locked { get; set; } = new();
    public Dictionary<string, List<string>> Groups { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<CraftPrefab> Prefabs { get; set; } = new();
    public void Validate()
    {
        Extent?.Validate();
        Hidden ??= new(); Locked ??= new(); Groups ??= new(StringComparer.OrdinalIgnoreCase); Prefabs ??= new();
        if (Hidden.Count > 50000 || Locked.Count > 50000 || Groups.Count > 500 || Groups.Values.Any(g => g is null || g.Count > 20000) ||
            Prefabs.Count > 500 || Prefabs.Any(p => p is null || p.Name.Length is < 1 or > 80 || p.Parts is null || p.Parts.Count is < 1 or > 500))
            throw new InvalidDataException("Too many hidden, locked, grouped or prefab entries.");
        foreach (var id in Hidden.Concat(Locked).Concat(Groups.Values.SelectMany(g => g))) _ = CraftActor.ParseId(id);
        if (Groups.Keys.Any(k => k.Length is < 1 or > 80 || k.Any(char.IsControl)))
            throw new InvalidDataException("Group names are 1 to 80 characters.");
        foreach (var part in Prefabs.SelectMany(p => p.Parts))
        {
            _ = CraftActor.ParseId(part.TemplateId);
            if (!float.IsFinite(part.DX) || !float.IsFinite(part.DY) || !float.IsFinite(part.DZ) || Math.Abs(part.DX) > 320 ||
                Math.Abs(part.DY) > 320 || Math.Abs(part.DZ) > 320 || !float.IsFinite(part.Scale) || part.Scale is < .1f or > 10 ||
                part.Name.Length is < 1 or > 120)
                throw new InvalidDataException("A prefab part lies more than 320 metres from its prefab's centre or has an invalid name or scale.");
            if (part.PortalDestination is not null)
            {
                if (part.Kind != "Portal") throw new InvalidDataException($"{part.Name} is not a portal.");
                part.PortalDestination.Validate();
            }
            if (part.MerchantStock is not null)
            {
                if (part.Kind != "NPC") throw new InvalidDataException($"{part.Name} is not an NPC.");
                CraftStockOffer.Validate(part.MerchantStock);
            }
        }
    }
}

/// <summary>The rectangle of game landblocks displayed and edited in a World Craft project.</summary>
public sealed record CraftExtent(int MinX, int MinY, int Width, int Height)
{
    public bool Contains(int blockX, int blockY) =>
        blockX >= MinX && blockX < MinX + Width && blockY >= MinY && blockY < MinY + Height;

    public bool Contains(uint cell) => Contains((int)(cell >> 24), (int)((cell >> 16) & 255));

    public void Validate()
    {
        if (Width is < 1 or > 256 || Height is < 1 or > 256 || MinX < 0 || MinY < 0 || MinX > 256 - Width || MinY > 256 - Height)
            throw new InvalidDataException("The editable area must be within the 256 by 256 landblock map.");
    }
}

public sealed class CraftDocument
{
    /// <summary>Schema 3 adds destinations and stock, schema 4 adds regions, and schema 5 adds Grade 1 authoring.</summary>
    public const int CurrentSchema = 5;
    public int Schema { get; set; } = 2;
    public List<CraftActor> Actors { get; set; } = new();
    public List<CraftRegion> Regions { get; set; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<CraftQuest>? Quests { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<int, CraftLandVertex>? Land { get; set; }
    public Dictionary<string, CraftPoint> PlayerStarts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public CraftClimate Climate { get; set; } = new();
    public CraftEditorState Editor { get; set; } = new();
    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Json))!;
    public void Validate()
    {
        Actors ??= new(); Regions ??= new(); PlayerStarts ??= new(StringComparer.OrdinalIgnoreCase); Climate ??= new(); Editor ??= new();
        if (Schema is < 1 or > CurrentSchema || Actors.Count > 20000 || Actors.Select(a => CraftActor.ParseId(a.Id)).Distinct().Count() != Actors.Count)
            throw new InvalidDataException("Unsupported world schema or duplicate/excessive actor IDs.");
        foreach (var actor in Actors) actor.Validate();
        if (Regions.Count > 128 || Regions.Any(r => r is null) || Regions.Select(r => r.Id).Distinct().Count() != Regions.Count)
            throw new InvalidDataException("A world can have up to 128 regions with unique IDs.");
        foreach (var region in Regions) region.Validate();
        if (Quests is { } quests)
        {
            if (quests.Count > 128 || quests.Any(q => q is null) || quests.Select(q => q.Id).Distinct().Count() != quests.Count)
                throw new InvalidDataException("A world can have up to 128 authored quests with unique IDs.");
            foreach (var quest in quests) quest.Validate();
        }
        if (Land is { } land && (land.Count > CraftLandVertex.Limit || land.Any(p => !CraftLandVertex.IsValid(p.Key, p.Value))))
            throw new InvalidDataException($"Terrain edits must use valid vertices. A project can hold up to {CraftLandVertex.Limit:N0} edits.");
        foreach (var start in PlayerStarts)
        {
            // Asheron's Call 2: Legions has five peoples (Fallen Kings had three); the names are the engine's SpeciesType names.
            if (start.Key is not ("Human" or "Lugian" or "Tumerok" or "Empyrean" or "Drudge"))
                throw new InvalidDataException("Start species must be Human, Lugian, Tumerok, Empyrean or Drudge.");
            start.Value.Validate();
        }
        Climate.Validate();
        Editor.Validate();
    }
    public static CraftDocument Load(string path)
    {
        if (!File.Exists(path)) return new();
        var doc = JsonSerializer.Deserialize<CraftDocument>(File.ReadAllText(path), Json) ?? throw new InvalidDataException("Empty world craft document.");
        doc.Validate(); return doc;
    }
    public void Save(string path)
    {
        Validate();
        if (Quests?.Count == 0) Quests = null;
        if (Land?.Count == 0) Land = null;
        Schema = Quests is not null || Land is not null || Actors.Any(a => a.Role != CraftPlacementRole.Inherit || a.Loot is not null) ||
            Editor.Prefabs.Any(p => p.Parts.Any(a => a.Role != CraftPlacementRole.Inherit || a.Loot is not null)) ? 5 : Regions.Count > 0 ? 4 :
            Actors.Any(a => a.PortalDestination is not null || a.MerchantStock is not null) ||
            Editor.Prefabs.Any(p => p.Parts.Any(a => a.PortalDestination is not null || a.MerchantStock is not null)) ? 3 : 2;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        { JsonSerializer.Serialize(stream, this, Json); stream.Flush(true); }
        if (File.Exists(path))
        {
            var backup = Path.Combine(Path.GetDirectoryName(path)!, "craft-backups", $"world-craft-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}.json");
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!); File.Copy(path, backup);
        }
        File.Move(temporary, path, true);
    }
}
