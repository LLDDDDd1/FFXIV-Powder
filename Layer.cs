using System.Numerics;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
namespace PowderGif;

/// 画面里的一张图。载入在后台进行，其余成员只在界面线程访问。
sealed class Layer : IDisposable
{
    // 同时切太多大图会占满内存
    static readonly SemaphoreSlim Gate = new(2);

    public string Source;
    public Placement Spatial;
    public Vector3 Center => new(X, Height, Spatial.Z);
    public float Speed, Size, X, Height, Brightness;
    /// 当前图集写入的亮度和边长上限，拖动亮度时先用它换算预览
    public float Baked = 1;
    public int Limit;

    public Sheet? Sheet { get; private set; }
    public Timing? Plan { get; private set; }
    public IDalamudTextureWrap[] Textures { get; private set; } = [];
    public string? Error { get; private set; }
    public int Percent { get; private set; }
    public bool Loading => loading != null;
    public bool Ready => loading == null && Sheet != null && Plan != null;
    public Spec Spec => new(Source, Speed, Size, X, Height, Brightness) { Spatial = Spatial };
    /// 显存占用，含各级 mip
    public long Memory => Sheet is { } s ? (long)s.Side * s.Side * (s.Packed == null ? 4 : s.Parts) * 4 / 3 : 0;
    public Box Box => new(X, Height, Stage.Meters(Sheet?.Width ?? 1, Sheet?.Height ?? 1, Size) * Spatial.Stretch, Sheet?.Foot ?? 1);

    CancellationTokenSource? cancel;
    Task<(Sheet Sheet, IDalamudTextureWrap[] Textures, float Light, int Side)>? loading;

    public Layer(Spec s)
    {
        (Source, Speed, Size, X, Height, Brightness) = s;
        Spatial = s.Spatial is { } sp ? (sp.Fx == null ? sp with { Fx = new() } : sp) : Placement.Default;
    }

    /// keep 为真时把结果存进切图缓存
    public void Load(int side, Gallery gallery, Cache cache, bool keep, CancellationToken closing)
    {
        Stop();
        var token = (cancel = CancellationTokenSource.CreateLinkedTokenSource(closing)).Token;
        var (file, light) = (Source, Brightness);
        (Percent, Error) = (0, null);
        loading = Task.Run(async () =>
        {
            await Gate.WaitAsync(token);
            try
            {
                if (!File.Exists(file)) throw new FileNotFoundException(L.T("找不到文件  ", "File not found: ") + file);
                double brightness = (double)(decimal)light;
                // 图库里的图优先用切好的结果。其他文件只是预览，应用后才缓存。
                var hash = gallery.Contains(file) ? gallery.Hash(file) : null;
                var result = hash == null ? null : cache.Find(hash, side, brightness);
                bool made = result == null;
                result ??= Sheet.Load(file, side, new Progress(p => Percent = p), token, brightness);
                var spec = result.Packed == null ? RawImageSpecification.Bgra32(result.Side, result.Side) : new(result.Side, result.Side, 98); // DXGI BC7_UNORM
                var wraps = new List<IDalamudTextureWrap>();
                try
                {
                    for (int i = 0; i < result.Parts; i++) wraps.Add(await Plugin.Textures.CreateFromRawAsync(spec, result.Preview(i), "PowderGif", token));
                }
                catch { Release(wraps); throw; }
                if (made && keep && hash != null) _ = Task.Run(() => cache.Save(hash, side, brightness, result));
                return (result, wraps.ToArray(), light, side);
            }
            finally { Gate.Release(); }
        }, token);
    }

    sealed class Progress(Action<int> set) : IProgress<int> { public void Report(int value) => set(value); }

    /// 载入刚完成（或失败）时返回 true。重新切图期间一直显示旧的。
    public bool Poll()
    {
        if (loading is not { IsCompleted: true } done) return false;
        loading = null;
        cancel?.Dispose();
        cancel = null;
        if (done.IsCompletedSuccessfully)
        {
            Release(Textures);
            (Sheet, Textures, Baked, Limit) = done.Result;
            Replan();
        }
        else if (!done.IsCanceled)
        {
            Plugin.Log.Error(done.Exception!, L.T("读取失败", "Read failed"));
            var shown = done.Exception!.InnerExceptions[0];
            Error = L.T("读取失败  ", "Could not load image: ") + (shown is OutOfMemoryException ? L.T("内存不足", "Out of memory") : shown.Message);
            Clear(); // 换图失败时不能留着上一张
        }
        return true;
    }

    public void Replan()
    {
        (Plan, Error) = (null, null);
        if (Sheet == null) return;
        try { Plan = Timing.Plan(Sheet.Delays, Speed); }
        catch (InvalidDataException e) { Error = e.Message; }
    }

    public string Hint()
    {
        if (Error != null) return Error;
        if (Sheet is not { } s || Plan is not { } p) return "";
        int used = p.Keys.Select(k => k.Frame).Distinct().Count();
        return s.SourceCount == 1 ? L.T("静态图，速度设置不影响画面", "Speed has no effect on still images.")
            : s.SourceCount > s.Count ? L.T($"原图 {s.SourceCount} 帧，超过 {Sheet.MaxFrames} 帧上限，已均匀抽为 {s.Count} 帧，时长不变", $"{s.SourceCount} frames exceed the {Sheet.MaxFrames} frame limit. Sampled {s.Count} frames evenly, preserving duration.")
            : used < s.Count ? L.T($"30 fps 下显示 {used} / {s.Count} 帧，降低速度可保留更多帧", $"Showing {used} of {s.Count} frames at 30 fps. Reduce speed to show more frames.") : "";
    }

    void Clear()
    {
        Release(Textures);
        (Sheet, Plan, Textures) = (null, null, []);
    }

    void Stop()
    {
        var cts = cancel;
        cancel = null;
        cts?.Cancel();
        var task = loading;
        loading = null;
        if (task != null)
            task.ContinueWith(t => { if (t.IsCompletedSuccessfully) Release(t.Result.Textures); else _ = t.Exception; cts?.Dispose(); });
        else
            cts?.Dispose();
    }

    public void Dispose() { Stop(); Clear(); }

    static void Release(IEnumerable<IDalamudTextureWrap> wraps) { foreach (var wrap in wraps) wrap.Dispose(); }
}
