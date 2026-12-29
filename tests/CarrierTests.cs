using System.IO.Compression;
using System.Text.Json.Nodes;
using Lumina;
using Lumina.Data;
using PowderGif;

static class CarrierTests
{
    static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception(detail);
    }

    public static void Run(string sqpack, string dest, string image)
    {
        Directory.CreateDirectory(dest);
        var language = Environment.GetEnvironmentVariable("POWDER_EXCEL_LANGUAGE") ?? "ChineseSimplified";
        using var game = new GameData(sqpack, new LuminaOptions
        {
            DefaultExcelLanguage = Enum.Parse<Language>(language),
            PanicOnSheetChecksumMismatch = false
        });
        var list = CarrierCatalog.Load(game);
        Console.WriteLine($"Clothing {list.Clothes.Length}, minions {list.Pets.Length}");
        var all = list.Clothes.Concat(list.Pets).ToArray();
        var outfit = list.Clothes.First(c => c.Target.Model == 469 && c.Target.Variant == 1).Target;
        var pet = list.Pets.First(c => c.Target.Id == 1).Target;
        Check(pet.Key == "m8003b0001" && list.Find(pet)!.Matches("#1"), "Minion identity");
        Check(list.Find(outfit)!.Matches(outfit.Name) && list.Find(outfit)!.Matches("E0469"), "Search");
        try { list.Resolve(game, pet with { Model = pet.Model + 1 }); throw new Exception("stale selection"); }
        catch (InvalidDataException) { }
        int native = 0;
        foreach (var choice in all)
        {
            var t = choice.Target;
            if (choice.Native != 0)
            {
                try { list.Resolve(game, t); throw new Exception("native VFX overwritten"); }
                catch (InvalidOperationException) { }
                native++;
            }
            var plan = list.Resolve(game, t with { Hide = true, ReplaceEffect = choice.Native != 0 });
            var imc = game.GetFile(t.Imc)!.Data;
            var at = CarrierPlan.Entry(t, imc);
            var change = plan.Changes.Last()!["Manipulation"]!;
            var entry = change["Entry"]!;
            Check(change["PrimaryId"]!.GetValue<int>() == t.Model && change["Variant"]!.GetValue<int>() == t.Variant, t.Code);
            Check(entry["MaterialId"]!.GetValue<byte>() == imc[at] &&
                entry["DecalId"]!.GetValue<byte>() == imc[at + 1] &&
                entry["MaterialAnimationId"]!.GetValue<byte>() == imc[at + 5] &&
                entry["SoundId"]!.GetValue<int>() == (BitConverter.ToUInt16(imc, at + 2) >> 10), "IMC data changed");
            int fx = entry["VfxId"]!.GetValue<int>();
            Check(fx != 0 && fx != choice.Native && plan.Effect == t.Effect(fx) && !game.FileExists(plan.Effect), "VFX collision");
            Check(plan.UseNecks != t.Pet && plan.Models.Count > 0 && plan.Changes.Count == (t.Pet ? 1 : 6), t.Code);
            if (t.Pet)
                Check(change["SecondaryId"]!.GetValue<int>() == t.Body && change["ObjectType"]!.ToString() == "Monster", "pet slot");
            else
            {
                ulong eqp = 0;
                foreach (var c in plan.Changes.Take(5))
                {
                    var m = c!["Manipulation"]!;
                    Check(m["SetId"]!.GetValue<int>() == t.Model, "EQP target");
                    eqp |= m["Entry"]!.GetValue<ulong>();
                }
                Check(eqp == 0x03C0170909016001, "ghost visibility");
            }
            foreach (var (path, bytes) in plan.Models)
            {
                var old = game.GetFile(path)!.Data;
                int bit = ModelVisibility.Used(bytes, t.Pet) ^ ModelVisibility.Used(old, t.Pet);
                Check(bit > 0 && (bit & (bit - 1)) == 0 && (entry["AttributeMask"]!.GetValue<int>() & bit) == 0, t.Code);
                Check(bytes.AsSpan(BitConverter.ToInt32(bytes, 16)).SequenceEqual(old.AsSpan(BitConverter.ToInt32(old, 16))), path);
                for (int v = 0; v <= BitConverter.ToUInt16(imc); ++v)
                    if (v != t.Variant)
                        Check((BitConverter.ToUInt16(imc, t.Pet ? 6 + v * 6 : 12 + v * 30) & bit) != 0, "other variant hidden");
            }
        }
        Console.WriteLine($"{all.Length} variants checked, {native} protected native effects");
        Piece[] pieces = [new(Sheet.Load(image, 1024), 1, 1, .94, .3, new() { Fixed = true, Z = -.6f, RY = 35 })];
        var ghost = new Settings("Test", "", "");
        var (folder, id) = Package.Install(dest, "Switch", pieces, ghost);
        var dir = Path.Combine(dest, folder);
        foreach (var t in new[] { pet, pet with { Hide = true }, outfit with { Hide = true }, outfit, Carrier.Ghost })
        {
            var plan = t == Carrier.Ghost ? null : list.Resolve(game, t);
            var s = ghost with { Carrier = plan };
            var pmp = Path.Combine(dest, $"{t.Key}-{t.Hide}.pmp");
            Package.Save(pmp, pieces, s);
            Package.Update(dir, id, pieces, s);
            Package.Clean(dir);
            using var zip = ZipFile.OpenRead(pmp);
            using var reader = new StreamReader(zip.GetEntry("meta.json")!.Open());
            var data = JsonNode.Parse(reader.ReadToEnd())!["DefaultData"]!;
            var live = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "meta.json")))!["DefaultData"]!;
            Check(JsonNode.DeepEquals(data["Manipulations"], live["Manipulations"]), "PMP vs install");
            var paths = data["Files"]!.AsObject();
            var files = live["Files"]!.AsObject();
            Check(paths.Count == files.Count && paths.All(p => zip.GetEntry(p.Value!.ToString().Replace('\\','/'))?.Length > 0), pmp);
            Check(paths.Single(p => p.Key.EndsWith(".avfx")).Key == (plan?.Effect ?? Carrier.Ghost.Effect(1)), t.Code);
            if (plan != null)
            {
                Check(paths.All(p => !p.Key.Contains("e0137")), "ghost mapping leaked");
                Check(paths.Count(p => p.Key.EndsWith(".mdl")) == plan.Models.Count + (plan.UseNecks ? 3 : 0), "model mappings");
                if (!t.Hide) Check(plan.Changes.Count == 1 && plan.Models.Count == 0, "visible");
            }
            var retained = files.Select(p => Path.Combine(dir, p.Value!.ToString())).ToHashSet();
            Check(Directory.GetFiles(Path.Combine(dir, "effect"), "sprite_*").All(retained.Contains), "stale effects");
            Console.WriteLine($"{t.Code} hide={t.Hide} files={paths.Count}");
        }
    }
}
