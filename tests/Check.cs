// 用法：Check <gif> <桌面版 --export 产出的 pmp> <空的临时目录>
//       Check --limits <gif>...   检查边界帧数，文件名形如 200_70.gif（帧数_每帧毫秒），导出的 pmp 再交给 play.py 逐帧核对
//       Check --bc7 <gif> <输出>   导出图集的原始像素与 BC7 数据，用来核对画质
//       Check --stage   预览的比例与取景
//       Check --gallery <空的临时目录> <gif> <另一张 gif>   图库存取
//       Check --frames <图片>...   逐帧解码结果写到 <图片>.raw，由 formats.py 调用
//       Check --multi <输出 pmp> <文件*速度*大小*高度*左右>...   多图导出，交给 multi.py 核对
//       Check --cache <空目录> <图片>...   核对切图缓存
//       Check --bad <图片>...   确认坏文件会被拒绝
//       Check --dim <不超过 127 帧的 gif>   亮度换算
//       Check --export <gif> <输出 pmp>   默认参数导出
//       Check --install <gif> <空的临时目录>   多段动图的安装、更新与清理
// 1. 与桌面版 1.1.0 比对，只允许脖子隐藏和关键帧上限这两处修复带来的差异
// 2. 模拟 Penumbra 根目录，检查安装、更新、清理和越权保护
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using PowderGif;

static void Ok(bool ok, string what) { if (!ok) throw new Exception("失败：" + what); Console.WriteLine("  通过  " + what); }
if (args[0] == "--preview-check")
{
    foreach (var file in args[1..])
    {
        using var audioInput = AudioSource.Open(file);
        var block = new byte[4096];
        int length = 0, count;
        while ((count = audioInput.Pcm.Read(block,0,block.Length)) > 0) length += count;
        Console.WriteLine($"{Path.GetFileName(file)}: {length} PCM bytes");
        if (length == 0) throw new Exception("silence");
    }
    using var preview = new AudioPreview(args[1], new(args[1], "test", 0, false));
    preview.Playback.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
    var loop = new AudioPreview(args[1], new(args[1], "test", 0, true));
    Thread.Sleep(1500);
    if (loop.Playback.IsCompleted) throw new Exception("loop stopped");
    loop.Dispose();
    try { loop.Playback.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult(); throw new Exception("Expected cancellation"); }
    catch (OperationCanceledException) { Console.WriteLine("stop OK"); }
    return;
}
if (args[0] is "--carriers" or "--spatial")
{
    try
    {
        if (args[0] == "--carriers") CarrierTests.Run(args[1], args[2], args[3]);
        else SpatialTests.Run(args[1], args[2], args[3], args.ElementAtOrDefault(4));
    }
    catch (Exception e) { Console.Error.WriteLine(e); Environment.ExitCode = 1; }
    return;
}
if (args[0] == "--sound") { SoundTests.Run(args[1], args[2], args[3]); return; }
if (args[0] == "--paste") { PasteTests.Run(args[1], args[2]); return; }
if (args[0] == "--setup")
{
    Ok(L.NeedsSetup("") && L.NeedsSetup(null) && L.NeedsSetup("bad"), "first run");
    Ok(!L.NeedsSetup("en") && !L.NeedsSetup("zh"), "saved languages");
    foreach (bool english in new[] { true, false, true })
    {
        L.English = english;
        Ok(L.Title == (english ? "Powder###PowderGif" : "粉末###PowderGif"), "stable window ID");
        Ok(Figure.All[0].Name == (english ? "Hyur (M)" : "人族男性"), "live figure translation");

    }
    var folder = Storage.Folder(args[1]);
    Ok(Storage.Folder(folder + "\\") == folder, "no nested PowderGif");
    Storage.Check(folder);
    Ok(Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length == 0, "clean probes");
    var oldGallery = Path.Combine(folder, "gallery");
    var next = Path.Combine(args[1], "new");
    Ok(Storage.Relocate(Path.Combine(oldGallery, "a.gif"), oldGallery, next) == Path.Combine(next, "a.gif"), "scene migration");
    Ok(Storage.Relocate("external.gif", oldGallery, next) == "external.gif", "external path preserved");
    Directory.CreateDirectory(next);
    File.WriteAllText(Path.Combine(next, "cache"), "keep");
    try { Storage.Check(next); throw new Exception("accepted blocked path"); }
    catch (IOException) { Ok(File.ReadAllText(Path.Combine(next, "cache")) == "keep", "blocked cache"); }
    return;
}


static byte[] Normal(string name, byte[] data)
{
    if (name.EndsWith(".avfx")) return Encoding.Latin1.GetBytes(Regex.Replace(Encoding.Latin1.GetString(data), "gif_[0-9a-f]{32}", "gif_X"));
    if (name != "meta.json") return data;
    var j = JsonNode.Parse(data)!;
    j["Identifier"] = "X"; j["LastWrite"] = "X";
    return Encoding.UTF8.GetBytes(Regex.Replace(j.ToJsonString(), "gif_[0-9a-f]{32}", "gif_X"));
}
static Dictionary<string, byte[]> Zip(string path)
{
    using var z = ZipFile.OpenRead(path);
    return z.Entries.ToDictionary(e => e.FullName, e => { using var s = e.Open(); using var m = new MemoryStream(); s.CopyTo(m); return Normal(e.FullName, m.ToArray()); });
}

// 读出 AVFX 里所有曲线的关键帧数和最大时间
static (int Keys, int Time) Curves(byte[] d)
{
    int keys = 0, time = 0;
    string Tag(int i) => new string(Encoding.ASCII.GetString(d, i, 4).Reverse().ToArray()).Trim('\0');
    for (int i = 0; i + 8 < d.Length; i++)
        if (Tag(i) == "KeyC" && BitConverter.ToInt32(d, i + 4) == 4) keys = Math.Max(keys, BitConverter.ToInt32(d, i + 8));
        else if (Tag(i) == "Keys") for (int q = i + 8, e = q + BitConverter.ToInt32(d, i + 4); q < e; q += 16) time = Math.Max(time, BitConverter.ToUInt16(d, q));
    return (keys, time);
}
static byte[] Avfx(Dictionary<string, byte[]> z) => z.First(k => k.Key.EndsWith(".avfx")).Value;

if (args[0] == "--limits")
{
    foreach (var file in args[1..])
    {
        var part = Path.GetFileNameWithoutExtension(file).Split('_').Select(int.Parse).ToArray();
        var limited = Sheet.Load(file, 1024);
        Ok(limited.SourceCount == part[0] && limited.Count == Math.Min(part[0], Sheet.MaxFrames) && limited.Delays.Sum() == part[0] * part[1], $"{part[0]} 帧 -> {limited.Count} 帧，{limited.Parts} 段，总时长不变");
        Ok(limited.Parts <= Sheet.MaxParts && limited.PerPart <= Timing.MaxKeys, $"{limited.Side}² 图集，每段最多 {limited.PerPart} 帧");
        foreach (var speed in new[] { .25, 1, 3 })
        {
            if (limited.Delays.Sum() * .03 / speed > Timing.MaxEnd)
            {
                try { Timing.Plan(limited.Delays, speed); throw new Exception("失败：过长应拒绝"); } catch (InvalidDataException) { Ok(true, $"{speed} 倍速单轮过长，已拒绝"); }
                continue;
            }
            var test = Path.ChangeExtension(file, $".{speed}.pmp");
            Package.Save(test, [new(limited, speed, 1, .94)], new("t", "", ""));
            var (keys, time) = Curves(Avfx(Zip(test)));
            Ok(keys <= 127 && time < 16383, $"{speed} 倍速：关键帧 {keys}，最大时间 {time}");
        }
    }
    return;
}

if (args[0] == "--gallery")
{
    var list = new List<GalleryItem>();
    var store = new Gallery(Path.Combine(args[1], "gallery"), list);
    string own = Path.Combine(args[1], "原图.gif"), same = Path.Combine(args[1], "改名.gif");
    File.Copy(args[2], own); File.Copy(args[2], same);
    var first = store.Import(own);
    Ok(File.ReadAllBytes(store.Source(first.Hash, first.Extension)).AsSpan().SequenceEqual(File.ReadAllBytes(own)) && new FileInfo(store.Thumb(first.Hash)).Length > 500, "存入副本和缩略图");
    store.Remember(first, "甲", 1, 1, .94f);
    var second = store.Import(args[3]);
    store.Remember(second, "乙", 2, .5f, .3f);
    store.Remember(store.Import(same), "甲二", 1.5f, 2, 1);
    Ok(list.Count == 2 && list[0] is { Name: "甲二", Speed: 1.5f, Size: 2, Height: 1 } && list[1].Name == "乙", "内容相同只留一份，参数更新并排到最前");
    File.Delete(own);
    var again = store.Import(store.Source(first.Hash, first.Extension));
    Ok(again == first && Sheet.Load(store.Source(first.Hash, first.Extension), 1024).Count > 0, "原文件删除后仍可从图库载入");
    // 多张图的画面
    GalleryItem Part(Stored f, float x) => new() { Hash = f.Hash, Extension = f.Extension, Bytes = f.Bytes, X = x, Size = .5f };
    var set1 = store.Remember("合影", [Part(first, -1), Part(second, 2), Part(first, 3)]);
    Ok(list.Count == 3 && list[0] == set1 && set1.Parts().Select(p => p.X).SequenceEqual([-1f, 2, 3]) && list.Count(i => i.Layers.Count == 0) == 2, "画面单独成一项，不影响单张图");
    store.Remember("合影", [Part(second, 0), Part(first, 1), Part(first, 2)]);
    Ok(list.Count == 3 && list[0].Layers[0].Hash == second.Hash, "同名同图只更新位置");
    store.Remember("合影二", [Part(first, 0), Part(second, 0)]);
    Ok(list.Count == 4 && store.Bytes == first.Bytes + second.Bytes, "改名另存一套，占用不重复计算");
    var json = System.Text.Json.JsonSerializer.Serialize(list); var loaded = System.Text.Json.JsonSerializer.Deserialize<List<GalleryItem>>(json)!;
    Ok(loaded[1].Parts().Count == 3 && loaded[1].Layers[1].X == 1 && loaded[3].Parts().Count == 1, "保存再读取后不变");
    store.Remove(list.Single(i => i.Name == "甲二"));
    Ok(File.Exists(store.Source(first.Hash, first.Extension)), "其他画面还在用的图不会被删");
    store.Remember(first, "甲二", 1.5f, 2, 1);
    foreach (var s in list.Where(i => i.Layers.Count > 0).ToList()) store.Remove(s);
    Ok(list.Count == 2 && list.All(i => File.Exists(store.Source(i)) && File.Exists(store.Thumb(i.Hash))), "删掉画面后单张图仍在");
    // 搬家
    var from = store.Folder; var to = Path.Combine(args[1], "新位置", "gallery");
    File.WriteAllText(Path.Combine(from, "用户的文件.txt"), "x");
    var moved = list.SelectMany(i => new[] { store.Source(i), store.Thumb(i.Hash) }).ToDictionary(f => Path.GetFileName(f)!, File.ReadAllBytes);
    var blocked = Path.Combine(args[1], "挡路"); Directory.CreateDirectory(Path.Combine(blocked, Path.GetFileName(store.Source(list[1]))));
    try { store.CopyTo(blocked); throw new Exception("失败：应当报错"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    Ok(Directory.GetFiles(blocked).Length == 0 && moved.All(f => File.Exists(Path.Combine(from, f.Key))), "搬家中途失败会撤销，旧图库完好");
    store.CopyTo(to); store.Leave(store.Use(to));
    Ok(moved.All(f => File.ReadAllBytes(Path.Combine(to, f.Key)).AsSpan().SequenceEqual(f.Value)) && Directory.GetFiles(from).Select(Path.GetFileName).SequenceEqual(["用户的文件.txt"]), "搬家后内容一致，旧位置只剩用户的文件");
    Ok(store.Import(store.Source(first.Hash, first.Extension)) == first, "搬家后仍能识别图库里的图");
    store.Remove(list[0]);
    Ok(list.Count == 1 && !File.Exists(store.Source(first.Hash, first.Extension)) && !File.Exists(store.Thumb(first.Hash)) && File.Exists(same) && Directory.GetFiles(store.Folder).Length == 2, "移除只删副本，不动原文件，无临时文件");
    File.Copy(store.Thumb(second.Hash), Path.Combine(args[1], "thumb.png"));
    return;
}
if (args[0] == "--frames")
{
    // 逐帧写出预乘 BGRA 像素，交给 formats.py 与 Pillow 的结果比对
    foreach (var file in args[1..])
    {
        using var output = File.Create(file + ".raw");
        using var frames = Frames.Open(file);
        using var text = new BinaryWriter(output);
        text.Write(frames.Width); text.Write(frames.Height); text.Write(frames.Delays.Length);
        foreach (var d in frames.Delays) text.Write(d);
        for (int i = 0; i < frames.Delays.Length; i++)
        {
            using var copy = new System.Drawing.Bitmap(frames.Width, frames.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = System.Drawing.Graphics.FromImage(copy)) g.DrawImage(frames.Next(), new System.Drawing.Rectangle(0, 0, copy.Width, copy.Height), 0, 0, copy.Width, copy.Height, System.Drawing.GraphicsUnit.Pixel);
            var bits = copy.LockBits(new(0, 0, copy.Width, copy.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, copy.PixelFormat);
            var row = new byte[copy.Width * copy.Height * 4];
            System.Runtime.InteropServices.Marshal.Copy(bits.Scan0, row, 0, row.Length);
            copy.UnlockBits(bits);
            text.Write(row);
        }
    }
    return;
}
if (args[0] == "--bad")
{
    foreach (var file in args[1..])
        try { Sheet.Load(file, 1024); throw new Exception("失败：应拒绝 " + Path.GetFileName(file)); }
        catch (Exception e) when (e is InvalidDataException) { Ok(true, "拒绝 " + Path.GetFileName(file) + "：" + e.Message); }
    return;
}
if (args[0] == "--cache")
{
    string cacheRoot = Path.Combine(args[1], "cache"), notes = Path.Combine(cacheRoot, "用户的文件.txt");
    var store = new Cache(cacheRoot, 1L << 30);
    var tex = (Sheet s) => { var ms = new MemoryStream(); for (int i = 0; i < s.Parts; i++) s.WriteTexture(ms, i); return ms.ToArray(); };
    var hashes = new List<string>();
    var made = new List<Sheet>();
    var watch = new System.Diagnostics.Stopwatch();
    foreach (var file in args[2..])
    {
        var hash = $"{hashes.Count:x32}"; hashes.Add(hash);
        watch.Restart(); var cutSheet = Sheet.Load(file, 4096, brightness: .78); var cut = watch.ElapsedMilliseconds; made.Add(cutSheet);
        Ok(store.Find(hash, 4096, .78) == null, "没有缓存时返回空");
        store.Save(hash, 4096, .78, cutSheet);
        watch.Restart(); var hitSheet = store.Find(hash, 4096, .78)!; var hit = watch.ElapsedMilliseconds;
        Ok(cutSheet with { Delays = hitSheet.Delays, Atlas = hitSheet.Atlas, Packed = hitSheet.Packed } == hitSheet && cutSheet.Delays.SequenceEqual(hitSheet.Delays) && tex(cutSheet).AsSpan().SequenceEqual(tex(hitSheet)) && cutSheet.Preview(0).Span.SequenceEqual(hitSheet.Preview(0).Span),
            $"{Path.GetFileName(file)}：缓存与重新切图逐字节一致，{cut} → {hit} 毫秒");
        Ok(store.Find(hash, 4096, 1) == null && store.Find(hash, 2048, .78) == null, "参数不同不会误用");
    }
    File.WriteAllText(notes, "x");
    var one = Directory.GetFiles(cacheRoot, hashes[0] + "*").Single();
    store.Save(hashes[0], 4096, 1, made[0]);
    Ok(Directory.GetFiles(cacheRoot, hashes[0] + "*").Length == 1 && !File.Exists(one), "每张图只留一份");
    var good = Directory.GetFiles(cacheRoot, hashes[0] + "*").Single();
    var bytes = File.ReadAllBytes(good);
    int caught = 0;
    var random = new Random(1);
    for (int i = 0; i < 60; i++)
    {
        var bad = (byte[])bytes.Clone();
        if (i % 3 == 0) bad = bad[..random.Next(bad.Length)]; else bad[random.Next(i % 3 == 1 ? 200 : bad.Length)] ^= (byte)random.Next(1, 256);
        File.WriteAllBytes(good, bad);
        var got = store.Find(hashes[0], 4096, 1);
        if (got == null) { Ok(!File.Exists(good), ""); caught++; }
        else Ok(tex(got).AsSpan().SequenceEqual(tex(made[0])), "改动不影响内容");
    }
    Ok(caught > 50, $"60 个损坏的缓存，{caught} 个被识别并删除，其余内容仍正确");
    store.Save(hashes[0], 4096, 1, made[0]);
    foreach (var h in hashes) { File.SetLastWriteTimeUtc(Directory.GetFiles(cacheRoot, h + "*").Single(), DateTime.UtcNow.AddHours(-hashes.IndexOf(h) - 1)); }
    var last = Directory.GetFiles(cacheRoot, hashes[^1] + "*").Single();
    Ok(store.Find(hashes[^1], 4096, .78) != null, "读取会更新使用时间");
    store.SetLimit(new FileInfo(last).Length);
    Ok(Directory.GetFiles(cacheRoot, "*.sheet").SequenceEqual([last]) && store.Size == new FileInfo(last).Length, "超过上限时只留最近使用的");
    store.SetLimit(1L << 30);
    store.Move(Path.Combine(args[1], "新位置", "cache"));
    Ok(store.Size == 0 && Directory.GetFiles(cacheRoot).SequenceEqual([notes]), "换位置后旧缓存已清除，用户的文件保留");
    store.Save(hashes[0], 4096, 1, made[0]);
    Ok(store.Find(hashes[0], 4096, 1) != null, "新位置可用");
    store.Clear(); store.SetLimit(0); store.Save(hashes[0], 4096, 1, made[0]);
    Ok(store.Size == 0 && store.Find(hashes[0], 4096, 1) == null, "关闭后不写入");
    new Cache(@"?:\坏路径", 1 << 20).Save(hashes[0], 4096, 1, made[0]);
    Ok(true, "位置不可用时不影响使用");
    return;
}
if (args[0] == "--multi")
{
    // 每张图写成 文件*速度*大小*高度*左右
    var pieces = args[2..].Select(a => a.Split('*')).Select(a =>
    {
        double N(int i) => double.Parse(a[i], System.Globalization.CultureInfo.InvariantCulture);
        return new Piece(Sheet.Load(a[0], 1024), N(1), N(2), N(3), N(4));
    }).ToArray();
    try { Package.Save(args[1], pieces, new("多图", "", "")); Console.WriteLine($"  已写出 {pieces.Length} 张"); }
    catch (InvalidDataException e) { Console.WriteLine("  已拒绝：" + e.Message); if (File.Exists(args[1])) throw; }
    return;
}
if (args[0] == "--dim")
{
    // 逐像素核对亮度只改颜色、不改透明度
    var (full, dim) = (Sheet.Load(args[1], 1024), Sheet.Load(args[1], 1024, brightness: .78));
    for (int i = 0; i < full.Atlas.Length; i++)
        if (dim.Atlas[i] != (i % 4 == 3 ? full.Atlas[i] : (byte)Math.Round(full.Atlas[i] * .78))) throw new Exception("失败：亮度换算");
    Ok(true, "亮度只改颜色，不改透明度");
    return;
}
if (args[0] == "--export")
{
    var made = Sheet.Load(args[1], 4096);
    Package.Save(args[2], [new(made, 1, 1, .94)], new("t", "", ""));
    Console.WriteLine($"  {made.Parts} 段，最低可见像素在 {made.Foot:0.000}，地下 {new Box(0, .94f, Stage.Meters(made.Width, made.Height, 1), made.Foot).Sunk:0.00} 米");
    return;
}
if (args[0] == "--stage")
{
    static bool Near(float a, float b) => Math.Abs(a - b) < .01f;
    int cases = 0;
    foreach (var figure in Figure.All)
        foreach (var (w, h) in new[] { (1, 1), (640, 360), (300, 900), (2000, 50) })
            foreach (var size in new[] { .1f, 1, 3 })
                foreach (var center in new[] { -1f, .94f, 6 })
                    foreach (var x in new[] { -6f, 0, 1.7f })
                        foreach (var area in new System.Numerics.Vector2[] { new(440, 320), new(1180, 320), new(660, 480) })
                        {
                            Box one = new(x, center, Stage.Meters(w, h, size)), two = new(-1, 1, new(1, 1));
                            var t = Stage.Fit(area, [one, two], figure);
                            bool good = Near(Math.Max(one.Size.X, one.Size.Y), 2 * size) && Near(one.Size.X / one.Size.Y * h / w, 1);
                            foreach (var box in new[] { one, two })
                            {
                                var (min, max) = (t.Min(box), t.Max(box));
                                good &= Near((max.X - min.X) / t.Scale, box.Size.X) && Near((max.Y - min.Y) / t.Scale, box.Size.Y)
                                    && Near(((min.X + max.X) / 2 - t.Origin.X) / t.Scale, box.X) && Near((t.Origin.Y - (min.Y + max.Y) / 2) / t.Scale, box.Height)
                                    && min.X >= -.01f && min.Y >= -.01f && max.X <= area.X + .01f && max.Y <= area.Y + .01f;
                            }
                            good &= Near((t.FigureMin.X + t.FigureMax.X) / 2, t.Origin.X) && Near(t.FigureMax.Y, t.Origin.Y) && Near(t.FigureMax.X - t.FigureMin.X, 1.8f * t.Scale)
                                && t.Origin.Y - figure.Height * t.Scale >= 0 && t.Origin.Y <= area.Y && t.Origin.X - figure.Width / 2 * t.Scale >= -.01f && t.Origin.X + figure.Width / 2 * t.Scale <= area.X + .01f;
                            if (!good) throw new Exception($"失败：{figure.Name} {w}×{h} 大小 {size} 高度 {center} 左右 {x} {area} -> {t}");
                            cases++;
                        }
    Ok(true, $"{cases} 种组合比例和位置正确，所有图与人物都完整显示");
    return;
}
if (args[0] == "--bc7")
{
    var one = Sheet.Load(args[1], 2048);
    var pixels = one.Preview(0).ToArray();
    var time = System.Diagnostics.Stopwatch.StartNew();
    var coded = Bc7.Encode(pixels, one.Side);
    Console.WriteLine($"  {one.Side}² 编码 {time.ElapsedMilliseconds} 毫秒");
    File.WriteAllBytes(args[2] + ".bgra", pixels); File.WriteAllBytes(args[2] + ".bc7", coded);
    return;
}
if (args[0] == "--install")
{
    var time = System.Diagnostics.Stopwatch.StartNew();
    var many = Sheet.Load(args[1], 4096);
    Console.WriteLine($"  载入 {time.Elapsed.TotalSeconds:F1} 秒，{many.Parts} 段 {many.Side}²，每格 {many.Inner}，内存峰值 {System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64 >> 20} MB");
    var option = new Settings("多段", "", "");
    Piece[] Of(Sheet s, double size = 1) => [new(s, 1, size, .94)];
    var (name, key) = Package.Install(args[2], "粉末动图", Of(many), option);
    var at = Path.Combine(args[2], name);
    int Files() => Directory.GetFiles(Path.Combine(at, "effect"), "sprite_*").Length;
    Ok(Files() == many.Parts + 1, $"安装 {many.Parts} 张图集和 1 个特效");
    Package.Update(at, key, Of(many, 2), option);
    Ok(Files() == 2 * many.Parts + 2, "重载前保留旧文件");
    Package.Clean(at); Ok(Files() == many.Parts + 1, "清理全部旧分段");
    var few = Sheet.Load(args[3], 1024);
    Package.Update(at, key, Of(few), option); Package.Clean(at);
    Ok(Files() == 2, "多段改回单段后无残留");
    // 写到一半失败时，已写出的分段要清掉，原模组不受影响
    var kept = File.ReadAllText(Path.Combine(at, "meta.json"));
    many.Packed![many.Parts - 1] = null!;
    try { Package.Update(at, key, Of(many), option); throw new Exception("失败：应报错"); } catch (ArgumentNullException) { }
    Ok(Files() == 2 && File.ReadAllText(Path.Combine(at, "meta.json")) == kept && Directory.GetFiles(at, "*.tmp").Length == 0, "中途失败会清理并保留原模组");
    return;
}

var (gif, desktop, temp) = (args[0], args[1], args[2]);
var sheet = Sheet.Load(gif, 4096);
var set = new Settings("动图测试", "测试", "第一行\n第二行");
Piece[] one1 = [new(sheet, 1, 1, .94)], two2 = [new(sheet, 1, 2, .94)];

var pmp = Path.Combine(temp, "plugin.pmp");
Package.Save(pmp, one1, set);
Dictionary<string, byte[]> a = Zip(desktop), b = Zip(pmp);
string[] necks = ["1501", "1701", "1801"];
Ok(b.Keys.Except(a.Keys).ToHashSet().SetEquals(necks.Select(r => $"models/c{r}b0002_top.mdl")) && !a.Keys.Except(b.Keys).Any(), "比桌面版只多出三个脖子模型");
foreach (var k in a.Keys.Where(k => k != "meta.json" && !k.EndsWith(".avfx"))) if (!a[k].AsSpan().SequenceEqual(b[k])) throw new Exception("内容不同：" + k);
var (oldKeys, _) = Curves(Avfx(a)); var (newKeys, _) = Curves(Avfx(b));
Ok(newKeys <= 127, $"关键帧 桌面版 {oldKeys} -> 插件 {newKeys}");
if (oldKeys <= 127) Ok(Avfx(a).AsSpan().SequenceEqual(Avfx(b)), "桌面版未超限，特效逐字节一致");
var mb = JsonNode.Parse(b["meta.json"])!;
var eqp = mb["DefaultData"]!["Manipulations"]!.AsArray().Single(m => m!["Type"]!.GetValue<string>() == "Eqp")!;
Ok(eqp["Manipulation"]!["Entry"]!.GetValue<ulong>() == 0x03C0170000000000 && eqp["Manipulation"]!["SetId"]!.GetValue<int>() == 137, "写入隐藏脖子标志");
mb["DefaultData"]!["Manipulations"]!.AsArray().Remove(eqp);
foreach (var r in necks) mb["DefaultData"]!["Files"]!.AsObject().Remove($"chara/human/c{r}/obj/body/b0002/model/c{r}b0002_top.mdl");
Ok(JsonNode.DeepEquals(mb, JsonNode.Parse(a["meta.json"])), "其余元数据与桌面版一致");

var root = Directory.CreateDirectory(Path.Combine(temp, "mods")).FullName;
var (dir, id) = Package.Install(root, "粉末动图", one1, set);
var path = Path.Combine(root, dir);
Ok(dir == "粉末动图" && Package.Owns(path, id), "安装：" + dir);
var (dir2, id2) = Package.Install(root, "粉末动图", one1, set);
Ok(dir2 != dir && id2 != id, "重名时另建目录：" + dir2);

string Effect() => Directory.GetFiles(Path.Combine(path, "effect"), "*.avfx").Single();
var old = Effect();
var user = Path.Combine(path, "effect", "用户文件.txt"); File.WriteAllText(user, "x");
Package.Update(path, id, two2, set);
Ok(File.Exists(old), "重载前保留旧特效");
Package.Clean(path);
Ok(!File.Exists(old) && Effect() != old && File.Exists(user), "清理旧特效，不动其他文件");
Ok(Directory.GetFiles(path, "*.tmp").Length == 0, "无临时文件残留");
var meta = JsonNode.Parse(File.ReadAllText(Path.Combine(path, "meta.json")))!;
Ok(meta["DefaultData"]!["Files"]!.AsObject().All(f => File.Exists(Path.Combine(path, f.Value!.GetValue<string>()))), "更新后映射完整");

var before = File.ReadAllBytes(Path.Combine(path, "meta.json"));
try { Package.Update(path, Guid.NewGuid(), one1, set); throw new Exception("失败：应拒绝更新别人的模组"); }
catch (InvalidDataException) { }
Ok(File.ReadAllBytes(Path.Combine(path, "meta.json")).AsSpan().SequenceEqual(before), "标识不符时拒绝覆盖");
