using System.Globalization;
using System.IO.Compression;
namespace PowderGif;

/// 切好的图集存在磁盘上，图库切换时直接读取。每张图只留最近一种参数的结果，
/// 总量超过上限时先删最久没用的。缓存坏了或被删掉都只会重新切图，所以读写失败不报错。
sealed class Cache(string folder, long limit)
{
    // 切图算法或文件格式有变化时加一，旧缓存自动失效
    const int Version = 1;
    const string Suffix = ".sheet";
    readonly Lock gate = new();
    string folder = folder;

    /// 容量上限，字节。0 表示不使用缓存。
    public long Limit { get; private set; } = limit;
    /// 当前占用，字节
    public long Size { get; private set; }

    string Name(string hash, int side, double brightness) =>
        Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"{hash}-{side}-{brightness:0.####}-v{Version}{Suffix}"));

    public Sheet? Find(string hash, int side, double brightness)
    {
        lock (gate)
        {
            if (Limit == 0) return null;
            var file = Name(hash, side, brightness);
            if (!File.Exists(file)) return null;
            try
            {
                Sheet sheet;
                using (var input = File.OpenRead(file)) sheet = Read(input);
                Quietly(() => File.SetLastWriteTimeUtc(file, DateTime.UtcNow)); // 记下最近使用时间
                return sheet;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Quietly(() => File.Delete(file));
                return null;
            }
        }
    }

    public void Save(string hash, int side, double brightness, Sheet sheet)
    {
        lock (gate)
        {
            var file = Name(hash, side, brightness);
            if (Limit == 0 || File.Exists(file)) return;
            var tmp = file + ".tmp";
            Quietly(() =>
            {
                Directory.CreateDirectory(folder);
                using (var output = File.Create(tmp)) Write(output, sheet);
                foreach (var old in Files(hash + "-*" + Suffix)) old.Delete();
                File.Move(tmp, file, true);
            });
            Quietly(() => File.Delete(tmp));
            Trim();
        }
    }

    public void Remove(string hash) { lock (gate) { Delete(hash + "-*" + Suffix); Trim(); } }
    public void Clear() { lock (gate) { Delete("*" + Suffix); Trim(); } }
    public void SetLimit(long bytes) { lock (gate) { Limit = bytes; Trim(); } }

    /// 换位置。缓存可以重新生成，旧的直接删除，不搬。
    public void Move(string dest)
    {
        lock (gate)
        {
            if (string.Equals(dest, folder, StringComparison.OrdinalIgnoreCase)) return;
            Delete("*" + Suffix);
            Quietly(() => Directory.Delete(folder)); // 只删空目录
            folder = dest;
            Trim();
        }
    }

    /// 清理到上限以内，并重新统计占用
    public void Trim()
    {
        lock (gate)
        {
            long total = 0;
            foreach (var file in Files("*" + Suffix).OrderByDescending(f => f.LastWriteTimeUtc))
            {
                long size = file.Length;
                if (total + size > Limit && Quietly(file.Delete)) continue;
                total += size;
            }
            Size = total;
        }
    }

    // 只处理本插件命名的文件，用户放进来的其他文件不碰
    FileInfo[] Files(string pattern)
    {
        try { return Directory.Exists(folder) ? new DirectoryInfo(folder).GetFiles(pattern) : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    void Delete(string pattern) { foreach (var file in Files(pattern)) Quietly(file.Delete); }

    static bool Quietly(Action action)
    {
        try { action(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    static void Write(Stream output, Sheet s)
    {
        using var zip = new GZipStream(output, CompressionLevel.Fastest);
        using var w = new BinaryWriter(zip);
        foreach (int n in new[] { s.Width, s.Height, s.Side, s.Columns, s.Cell, s.Pad, s.SourceCount, s.Count, s.Packed?.Length ?? 0 }) w.Write(n);
        w.Write(s.Foot);
        foreach (int d in s.Delays) w.Write(d);
        foreach (var data in s.Packed ?? [s.Atlas]) { w.Write(data.Length); w.Write(data); }
    }

    static Sheet Read(Stream input)
    {
        using var zip = new GZipStream(input, CompressionMode.Decompress);
        using var r = new BinaryReader(zip);
        var n = new int[9];
        for (int i = 0; i < n.Length; i++) n[i] = r.ReadInt32();
        var (width, height, side, columns, cell, pad, source, count, parts) = (n[0], n[1], n[2], n[3], n[4], n[5], n[6], n[7], n[8]);
        // 校验和要读完才知道对不对，先挡住离谱的数值，避免按坏数据申请内存
        Require(width > 0 && height > 0 && side is >= 16 and <= 4096 && columns is >= 1 and <= 64 && cell > 2 * pad && pad >= 0 && (long)columns * cell <= side);
        Require(count is >= 1 and <= Sheet.MaxFrames && parts is >= 0 and <= Sheet.MaxParts);
        float foot = r.ReadSingle();
        var delays = new int[count];
        for (int i = 0; i < count; i++) delays[i] = r.ReadInt32();
        var data = new byte[Math.Max(1, parts)][];
        for (int i = 0; i < data.Length; i++)
        {
            int length = r.ReadInt32();
            Require(length > 0 && length <= side * side * 4);
            zip.ReadExactly(data[i] = new byte[length]);
        }
        Require(zip.ReadByte() == -1); // 读到结尾才会核对校验和
        return new(width, height, delays, side, columns, cell, pad, parts == 0 ? data[0] : [], source, foot, parts == 0 ? null : data);

        static void Require(bool ok) { if (!ok) throw new InvalidDataException(L.T("缓存已损坏", "Corrupt cache")); }
    }
}
