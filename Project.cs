using System.IO.Compression;
using System.Text.Json;
namespace PowderGif;

/// 重新打开一张图需要的全部信息
public sealed record Spec(string Source, float Speed, float Size, float X, float Height, float Brightness)
{
    public Placement Spatial { get; init; } = Placement.Default;
}

/// 正在编辑的画面
public sealed class Scene
{
    public string Name { get; set; } = "";
    public int Selected { get; set; }
    public List<Spec> Layers { get; set; } = [];
    public Carrier Target { get; set; } = Carrier.Ghost;
    public SoundTrack? Audio { get; set; }
    public bool Same(Scene? other) => other != null && Target == other.Target && Audio == other.Audio && Name == other.Name && Selected == other.Selected && Layers.SequenceEqual(other.Layers);
}

public sealed record Effects
{
    public float Alpha { get; init; } = 1;
    public float Glow { get; init; } = 1;
    public int Blend { get; init; }
    public float Bob { get; init; }
    public float Pulse { get; init; }
    public int Turns { get; init; }
    public int Orbit { get; init; }
    public float Seconds { get; init; } = 4;
    public float Delay { get; init; }
    public string Bone { get; init; } = "";
    /// 0 = 关闭，1 = 向下飘落，2 = 向上飘散
    public int EmitMode { get; init; }
    public float EmitRate { get; init; } = 4;
    public float EmitSpread { get; init; } = 1.2f;
    public float EmitSpeed { get; init; } = .8f;
    public float EmitDistance { get; init; } = 2.2f;
    public bool EmitTrail { get; init; } = true;

    internal static int BindPointId(string? bone) => bone switch
    {
        null or "" => 0,
        "j_kao" => 1,
        "j_ude_a_r" => 6,
        "j_ude_a_l" => 7,
        "j_sebo_c" => 28,
        "n_root" => 29,
        "j_kosi" => 31,
        "j_te_r" => 32,
        "j_te_l" => 33,
        "j_asi_d_r" => 34,
        "j_asi_d_l" => 35,
        "n_buki_r" => 77,
        "n_buki_l" => 78,
        _ when int.TryParse(bone, out int id) && id is >= 0 and <= 255 => id,
        _ => -1,
    };
    internal int BindId => BindPointId(Bone);
    internal bool Emitting => EmitMode is 1 or 2;
    internal float EmitDirection => EmitMode == 2 ? 1f : -1f;
    internal int EmitInterval => Math.Clamp((int)MathF.Round(30f / EmitRate), 2, 60);
    internal int EmitLife => Math.Clamp((int)MathF.Round(EmitDistance / EmitSpeed * 30f), 10, 1800);
    internal int EmitChildren(int emitterCount)
    {
        int budget = Math.Max(4, 96 / Math.Max(1, emitterCount));
        int needed = (int)MathF.Ceiling((float)EmitLife / EmitInterval) + 2;
        return Math.Clamp(needed, 4, budget);
    }
    internal bool Motion => !Emitting && (Bob != 0 || Pulse != 0 || Turns != 0 || Orbit != 0);
    internal bool Valid => Alpha is >= 0 and <= 1 && Glow is >= 0 and <= 8 && Blend is 0 or 1 or 2 or 4
        && Bob is >= 0 and <= 3 && Pulse is >= 0 and <= .95f && Math.Abs((long)Turns) <= 3 && Math.Abs((long)Orbit) <= 3
        && Seconds is >= .25f and <= 60 && Delay is >= 0 and <= 60 && Bone != null && BindId >= 0
        && EmitMode is 0 or 1 or 2 && EmitRate is >= .5f and <= 15 && EmitSpread is >= 0 and <= 4
        && EmitSpeed is >= .15f and <= 4 && EmitDistance is >= .3f and <= 6;
    internal int Start => (int)MathF.Round(Delay * 30);
    internal Timing Plan(Timing plan)
    {
        if (!Motion) return plan;
        int ticks = (int)MathF.Round(Seconds * 30);
        if (plan.Keys.Count == 1) return plan with { End = ticks };
        int repeats = Math.Min(Timing.MaxKeys / plan.Keys.Count, (int)MathF.Round((float)ticks / plan.End));
        if (repeats <= 1) return plan;
        return new(plan.End * repeats, Enumerable.Range(0, repeats)
            .SelectMany(i => plan.Keys.Select(k => (k.Time + i * plan.End, k.Frame))).ToList(), plan.Cycles * repeats);
    }
    internal int Period(int end) => Math.Clamp((int)MathF.Round(end / Math.Max(1, MathF.Round(end / (Seconds * 30)))), 2, Timing.MaxEnd - 1);
    internal float Wave(float t) => MathF.Sin(MathF.Tau * t);
    internal System.Numerics.Vector3 Position(System.Numerics.Vector3 origin, float t)
        => System.Numerics.Vector3.Transform(origin,System.Numerics.Matrix4x4.CreateRotationY(MathF.Tau * Orbit * t))
            + System.Numerics.Vector3.UnitY * Bob * Wave(t);
}

static class Project
{
    const long Limit = 1024L * 1024 * 1024;
    sealed record Archive(int Version, Scene Scene);
    static InvalidDataException Invalid() => new(L.T("工程无效、过大或版本不兼容。", "Invalid, oversized or unsupported project."));
    static void Validate(Scene s)
    {
        if (s == null || s.Name == null || s.Name.Length > 512 || s.Target == null || !Enum.IsDefined(s.Target.Kind)
            || s.Target.Name == null || s.Layers is not { Count: >= 1 and <= Package.MaxPieces }
            || s.Audio != null && (!(s.Audio.Volume is >= 0 and <= 1) || s.Audio.Name == null)) throw Invalid();
        foreach (var l in s.Layers)
        {
            if (l?.Spatial == null || !(l.Speed is >= .25f and <= 3 && l.Brightness is >= .4f and <= 1.2f &&
                l.Size is >= .1f and <= 3 && l.Height is >= -1 and <= 6 && l.X is >= -6 and <= 6)) throw Invalid();
            l.Spatial.Validate();
        }
    }

    static string Extension(string path, bool audio)
    {
        var ext = Path.GetExtension(path)?.ToLowerInvariant();
        if (audio ? ext is ".mp3" or ".wav" or ".flac" or ".aac" or ".m4a" or ".ogg" or ".scd"
            : ext is ".png" or ".apng" or ".jpg" or ".jpeg" or ".jfif" or ".gif") return ext!;
        throw Invalid();
    }

    public static void Save(string dest, Scene source, Func<SoundTrack,string> audioPath)
    {
        Validate(source);
        var tmp = dest + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var files = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
            {
                long total = 0;
                string Add(string file, bool audio)
                {
                    if (files.TryGetValue(file, out var saved)) return saved;
                    var key = $"media/{files.Count}" + Extension(file, audio);
                    using var input = File.OpenRead(file);
                    if (input.Length == 0 || (total += input.Length) > Limit) throw Invalid();
                    using var output = zip.CreateEntry(key, CompressionLevel.NoCompression).Open();
                    input.CopyTo(output);
                    return files[file] = key;
                }
                var s = new Scene { Name = source.Name, Target = source.Target, Selected = source.Selected,
                    Layers = source.Layers.ConvertAll(l => l with { Source = Add(l.Source, false) }),
                    Audio = source.Audio is { } a ? a with { Source = Add(audioPath(a), true) } : null };
                using var json = zip.CreateEntry("project.json").Open();
                JsonSerializer.Serialize(json, new Archive(1, s));
            }
            File.Move(tmp, dest, true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    public static Scene Open(string file, string cache)
    {
        using var zip = ZipFile.OpenRead(file);
        if (zip.Entries.Count > Package.MaxPieces + 2 || zip.GetEntry("project.json") is not { Length: <= 65536 } meta) throw Invalid();
        using var json = meta.Open();
        if (JsonSerializer.Deserialize<Archive>(json) is not { Version: 1 } archive) throw Invalid();
        var s = archive.Scene;
        Validate(s);
        var dir = Path.Combine(cache, "projects", Guid.NewGuid().ToString("N"));
        var paths = new Dictionary<string,string>();
        long total = 0;
        string Get(string key, bool audio)
        {
            var ext = Extension(key, audio);
            if (paths.TryGetValue(key, out var path)) return path;
            if (zip.GetEntry(key) is not { Length: > 0 } entry || (total += entry.Length) > Limit) throw Invalid();
            Directory.CreateDirectory(dir);
            path = Path.Combine(dir, paths.Count + ext);
            using var input = entry.Open();
            using var output = new FileStream(path, FileMode.CreateNew);
            var buffer = new byte[65536];
            int n;
            while ((n = input.Read(buffer)) > 0)
            {
                if (output.Position + n > entry.Length) throw Invalid();
                output.Write(buffer, 0, n);
            }
            if (output.Length != entry.Length) throw Invalid();
            return paths[key] = path;
        }
        try
        {
            s.Layers = s.Layers.ConvertAll(l => l with { Source = Get(l.Source, false) });
            if (s.Audio is { } a) s.Audio = a with { Source = Get(a.Source, true) };
            return s;
        }
        catch { if (Directory.Exists(dir)) Directory.Delete(dir, true); throw; }
    }

    public static void Clean(string root, IEnumerable<string> referenced)
    {
        var projects = Path.Combine(root, "projects");
        if (!Directory.Exists(projects)) return;
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in referenced)
        {
            if (string.IsNullOrWhiteSpace(file) || !Path.IsPathFullyQualified(file)) continue;
            var dir = Path.GetDirectoryName(Path.GetFullPath(file));
            if (!string.IsNullOrEmpty(dir)) keep.Add(dir);
        }
        foreach (var dir in Directory.GetDirectories(projects))
        {
            if (keep.Contains(Path.GetFullPath(dir))) continue;
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}

sealed class SceneHistory
{
    readonly List<Scene> entries = [];
    int index = -1;
    public bool CanUndo => index > 0;
    public bool CanRedo => index + 1 < entries.Count;
    public Scene Undo() => entries[--index];
    public Scene Redo() => entries[++index];
    public void Clear() { entries.Clear(); index = -1; }
    public bool Record(Scene s)
    {
        bool edited = index >= 0;
        if (edited)
        {
            var prior = entries[index];
            if (prior.Layers.SequenceEqual(s.Layers) && prior.Target == s.Target && prior.Audio == s.Audio && prior.Name == s.Name)
            {
                prior.Selected = s.Selected;
                return false;
            }
            entries.RemoveRange(index + 1, entries.Count - index - 1);
        }
        entries.Add(s);
        if (entries.Count > 80) entries.RemoveAt(0);
        index = entries.Count - 1;
        return edited;
    }

    public void Remap(string oldPath, string newPath)
    {
        foreach (var s in entries)
        {
            for (int i=0; i<s.Layers.Count; i++)
                if (s.Layers[i].Source == oldPath) s.Layers[i] = s.Layers[i] with { Source = newPath };
            if (s.Audio is {} track && track.Source == oldPath) s.Audio = track with { Source = newPath };
        }
    }

    public IEnumerable<string> Sources() => entries.SelectMany(s =>
        s.Layers.Select(l => l.Source).Concat(s.Audio is { } track ? [track.Source] : []));
}
