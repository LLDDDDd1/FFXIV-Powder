using PowderGif;

static class SoundTests
{
    public static void Run(string root, string gif, string jpg)
    {
        string At(string name) => Path.Combine(root, name);
        var pcm = GearSound.Load(At("tone.wav"), 1);
        File.WriteAllBytes(At("roundtrip.scd"), pcm.Bytes);
        foreach (var file in Directory.GetFiles(root, "tone.*").Append(At("roundtrip.scd")))
        {
            Console.WriteLine(file);
            var sound = GearSound.Load(file, 1);
            if (sound.Seconds is < 0.8 or > 1.25) throw new Exception("Duration: " + sound.Seconds);
            File.WriteAllBytes(file + ".result", sound.Bytes);
        }
        var quiet = GearSound.Load(At("tone.wav"), .25f);
        var wave = new Settings("Powder", "", "", pcm, true);
        var once = wave with { Audio = quiet, Loop = false };
        Piece[] pieces = [new(Sheet.Load(gif, 1024), 1, 1, .94), new(Sheet.Load(jpg, 1024), 1, 1, 1)];
        Package.Save(At("loop.pmp"), pieces, wave);
        Package.Save(At("eight.pmp"), Enumerable.Repeat(pieces[0], 8).ToArray(), wave);
        Package.Save(At("still.pmp"), pieces[1..], once);
        Package.Save(At("once.pmp"), pieces[..1], once);
        var (name, id) = Package.Install(root, "Test", pieces, wave);
        string folder = At(name);
        int Count() => Directory.GetFiles(Path.Combine(folder, "effect"), "*.scd").Length;
        if (Count() != 1) throw new Exception("Missing SCD");
        Package.Update(folder, id, pieces, once);
        if (Count() != 2) throw new Exception("Premature cleanup");
        Package.Clean(folder);
        if (Count() != 1) throw new Exception("Stale SCD");
        Package.Update(folder, id, pieces, new("Silent", "", ""));
        Package.Clean(folder);
        if (Count() != 0 || File.ReadAllText(Path.Combine(folder, "meta.json")).Contains(".scd")) throw new Exception("Mute");
        var store = new Gallery(At("gallery"), []);
        var audio = store.StoreAudio(new(At("tone.wav"), "tone.wav", .25f, true));
        var copy = store.Import(jpg);
        GalleryItem Part() => new() { Hash = copy.Hash, Extension = copy.Extension, Bytes = copy.Bytes };
        var a = store.Remember("A", [Part()], audio);
        var b = store.Remember("B", [Part(), Part()], audio);
        store.Remember("silent", [Part()]);
        if (store.Items.Count != 3) throw new Exception("Gallery collision");
        store.CopyTo(At("new"));
        var restored = System.Text.Json.JsonSerializer.Deserialize<GalleryItem>(
            System.Text.Json.JsonSerializer.Serialize(b));
        if (restored?.Audio != audio) throw new Exception("Track settings lost on reload");
        var old = store.Use(At("new"));
        store.Leave(old);
        store.Remove(a);
        if (!File.Exists(store.AudioPath(audio)) || b.Audio != audio) throw new Exception("Shared audio");
        store.Remove(b);
        if (File.Exists(store.AudioPath(audio)) || !File.Exists(At("tone.wav"))) throw new Exception("Cleanup");
        File.WriteAllBytes(At("bad.scd"), new byte[100]);
        try { GearSound.Load(At("bad.scd"), 1); throw new Exception("Bad SCD accepted"); }
        catch (InvalidDataException) { }
    }
}
