using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Security.Cryptography;
namespace PowderGif;

/// 图库里的一张图与它上次使用的参数，或由几张图摆成的一套画面
public sealed class GalleryItem
{
    public Placement Spatial { get; set; } = Placement.Default;
    public Carrier? Target { get; set; }
    public SoundTrack? Audio { get; set; }
    public string Hash { get; set; } = "";
    /// 副本的扩展名，旧记录都是 GIF
    public string Extension { get; set; } = "gif";
    public string Name { get; set; } = "";
    public float Speed { get; set; } = 1;
    public float Size { get; set; } = 1;
    public float X { get; set; }
    public float Height { get; set; } = .94f;
    public float Brightness { get; set; } = 1;
    public long Bytes { get; set; }
    public DateTime LastUsed { get; set; }
    /// 多张图组成的画面。此时外层只有 Hash（标识）、Name 和 LastUsed 有意义。
    public List<GalleryItem> Layers { get; set; } = [];

    public IReadOnlyList<GalleryItem> Parts() => Layers.Count > 0 ? Layers : [this];
}

/// 存入图库的副本
readonly record struct Stored(string Hash, string Extension, long Bytes);

/// 图库目录存放原图副本和缩略图，以内容哈希命名。原文件移动或删除后仍可使用。
sealed class Gallery(string folder, List<GalleryItem> items)
{
    string folder = Path.GetFullPath(folder);
    public string Folder => folder;
    public IReadOnlyList<GalleryItem> Items => items;
    public string Source(string hash, string extension) => Path.Combine(folder, hash + "." + extension);
    public string Source(GalleryItem item) => Source(item.Hash, item.Extension);
    public bool Contains(string file) => string.Equals(Path.GetDirectoryName(file), folder, StringComparison.OrdinalIgnoreCase);
    public string Thumb(string hash) => Path.Combine(folder, hash + ".png");

    /// 文件内容的标识。图库里的副本以它命名，不用重新计算。
    public string Hash(string file)
    {
        if (Contains(file)) return Path.GetFileName(file).Split('.')[0];
        using var input = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(input))[..32];
    }

    /// 复制文件并生成缩略图，可在后台线程调用。内容相同的只存一份。
    public Stored Import(string file)
    {
        var hash = Hash(file);
        long bytes = new FileInfo(file).Length;
        // 已经是图库里的副本
        if (Contains(file) && File.Exists(Thumb(hash))) return new(hash, Path.GetFileName(file)[(hash.Length + 1)..], bytes);
        Directory.CreateDirectory(folder);
        using var frames = Frames.Open(file); // 先确认能解码，再存副本
        Write(Source(hash, frames.Extension), tmp => File.Copy(file, tmp));
        Write(Thumb(hash), tmp => Shrink(frames, tmp));
        return new(hash, frames.Extension, bytes);
    }

    static void Write(string dest, Action<string> create)
    {
        if (File.Exists(dest)) return;
        var tmp = dest + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            create(tmp);
            File.Move(tmp, dest, true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    static void Shrink(Frames frames, string dest)
    {
        const int side = 160;
        // 开头常是空白帧，往后取一点
        var image = frames.Next();
        for (int i = Math.Min(frames.Delays.Length / 3, 30); i > 0; i--) image = frames.Next();
        double scale = (double)side / Math.Max(image.Width, image.Height);
        int w = Math.Max(1, (int)(image.Width * scale)), h = Math.Max(1, (int)(image.Height * scale));
        using var small = new Bitmap(side, side, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(image, new Rectangle((side - w) / 2, (side - h) / 2, w, h));
        }
        small.Save(dest, ImageFormat.Png);
    }

    public GalleryItem Remember(Stored file, string name, float speed, float size, float height, float brightness = 1, Carrier? target = null) =>
        Remember(name, [new() { Hash = file.Hash, Extension = file.Extension, Bytes = file.Bytes, Speed = speed, Size = size, Height = height, Brightness = brightness }], target: target);

    public string AudioPath(SoundTrack track) => Path.IsPathFullyQualified(track.Source)
        ? track.Source : Path.Combine(folder, Path.GetFileName(track.Source));

    public SoundTrack StoreAudio(SoundTrack track)
    {
        var src = AudioPath(track);
        if (IsCopy(track.Source) && File.Exists(src)) return track;
        using var input = File.OpenRead(src);
        string key = Convert.ToHexStringLower(SHA256.HashData(input))[..32];
        string file = "audio_" + key + Path.GetExtension(src).ToLowerInvariant();
        Directory.CreateDirectory(folder);
        input.Position = 0;
        Write(Path.Combine(folder, file), tmp =>
        {
            using var output = File.Create(tmp);
            input.CopyTo(output);
        });
        return track with { Source = file };
    }

    /// 记下这次使用的参数并排到最前。单张图按内容合并；多张图的画面按图片和名称合并，改名就另存一套。
    public GalleryItem Remember(string name, IReadOnlyList<GalleryItem> parts, SoundTrack? audio = null, Carrier? target = null)
    {
        GalleryItem item;
        if (parts.Count == 1) item = parts[0];
        else
        {
            var key = System.Text.Encoding.UTF8.GetBytes(name + "\n" + string.Join("\n", parts.Select(p => p.Hash).Order(StringComparer.Ordinal)));
            item = new() { Hash = Convert.ToHexStringLower(SHA256.HashData(key))[..32], Layers = [.. parts] };
        }
        item.Target = target ?? Carrier.Ghost;
        item.Audio = audio;
        (item.Name, item.LastUsed) = (name, DateTime.Now);
        items.RemoveAll(i => (i.Target ?? Carrier.Ghost) == item.Target && i.Audio?.Source == audio?.Source && i.Hash == item.Hash && (i.Layers.Count > 0) == (item.Layers.Count > 0));
        items.Insert(0, item);
        return item;
    }

    /// 图库用到的所有图片，不重复
    IEnumerable<GalleryItem> Images() => items.SelectMany(i => i.Parts()).DistinctBy(i => i.Hash);
    IEnumerable<string> AudioFiles() => items.Select(i => i.Audio).OfType<SoundTrack>()
        .Where(a => IsCopy(a.Source)).Select(AudioPath).Distinct(StringComparer.OrdinalIgnoreCase);
    static bool IsCopy(string source) => System.Text.RegularExpressions.Regex.IsMatch(source,
        @"\Aaudio_[0-9a-f]{32}\.(mp3|wav|flac|aac|m4a|ogg|scd)\z");
    IEnumerable<string> Files() => Images().SelectMany(i => new[] { Source(i), Thumb(i.Hash) }).Concat(AudioFiles());
    public long Bytes => Images().Sum(i => i.Bytes);

    /// 只删除图库里的副本，不动用户原来的文件。其他画面还在用的图保留。返回已删除图片的标识。
    public List<string> Remove(GalleryItem item)
    {
        items.Remove(item);
        if (item.Audio is { } audio && IsCopy(audio.Source) && !items.Any(i => i.Audio?.Source == audio.Source))
            Delete(AudioPath(audio));
        var used = Images().Select(i => i.Hash).ToHashSet();
        var gone = item.Parts().DistinctBy(p => p.Hash).Where(p => !used.Contains(p.Hash)).ToList();
        foreach (var part in gone) { Delete(Source(part)); Delete(Thumb(part.Hash)); }
        return gone.ConvertAll(p => p.Hash);
    }

    static void Delete(string file)
    {
        try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// 搬家第一步：把图库复制到新目录，可在后台线程调用。失败时撤销，旧目录始终完好。
    public void CopyTo(string dest)
    {
        var made = new List<string>();
        Directory.CreateDirectory(dest);
        try
        {
            var probe = Path.Combine(dest, Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllBytes(probe, [0]); // 图库是空的也要确认能写入
            File.Delete(probe);
            foreach (var file in Files().Where(File.Exists))
            {
                var to = Path.Combine(dest, Path.GetFileName(file));
                long size = new FileInfo(file).Length;
                if (File.Exists(to) && new FileInfo(to).Length == size) continue;
                made.Add(to);
                File.Copy(file, to, true);
                if (new FileInfo(to).Length != size) throw new IOException(L.T("复制不完整  ", "Incomplete copy: ") + to);
            }
        }
        catch { made.ForEach(Delete); throw; }
    }

    /// 搬家第二步：改用新目录，返回旧目录
    public string Use(string dest)
    {
        var old = folder;
        folder = Path.GetFullPath(dest);
        return old;
    }

    /// 搬家第三步：新目录里有的才从旧目录删除，其他文件不碰
    public void Leave(string old)
    {
        foreach (var file in Files())
            if (File.Exists(file)) Delete(Path.Combine(old, Path.GetFileName(file)));
        try { Directory.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { } // 只删空目录
    }
}
