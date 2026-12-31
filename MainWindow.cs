using System.Diagnostics;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Lumina.Excel.Sheets;
namespace PowderGif;

/// 后台任务只产出结果，界面状态全部在 Draw 里更新。
sealed partial class MainWindow : Window, IDisposable
{
    readonly Config config;
    readonly Penumbra penumbra;
    readonly FileDialogManager dialogs = new();
    readonly CancellationTokenSource closing = new();
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly Lazy<List<(uint Id, string Name)>> suits = new(FindSuits);
    readonly Glamourer glamourer;
    readonly Gallery gallery;
    readonly Cache cache;

    Task<string>? working;

    /// 画面里的图，后面的画在上面
    readonly List<Layer> layers = [];
    int selected;
    /// 画面对应的图库条目，增减图片后不再对应
    GalleryItem? current;
    /// 被图库里的画面替换掉的未保存画面
    (string Name, List<Spec> Layers, SoundTrack? Audio, Carrier Target)? previous;
    SoundTrack? audio;
    AudioPreview? preview;
    /// 拖动时固定比例，否则图会从鼠标下滑走
    (Stage Stage, Layer Layer, Vector2 Mouse, float X, float Height)? drag;

    string path, name = "", status = L.T("选择一张图片开始，建议使用透明背景", "Choose an image to begin. Transparent backgrounds work best.");
    bool failed;
    /// 从图库双击切换时，载入完成后直接写入
    bool applyWhenLoaded;
    /// 预览以外内容的高度，用来让预览填满窗口
    float footer = 200, options = 300;
    bool restored;
    /// 下次检查画面有没有变化的时间
    long nextSave;

    Layer? Chosen => selected < layers.Count ? layers[selected] : null;
    bool Loading => layers.Any(l => l.Loading);
    bool Ready => layers.Count > 0 && layers.All(l => l.Ready);

    public MainWindow(Config config, Penumbra penumbra, Glamourer glamourer, Gallery gallery, Cache cache) : base(L.Title)
    {
        this.config = config;
        this.penumbra = penumbra;
        this.glamourer = glamourer;
        this.gallery = gallery;
        this.cache = cache;
        pendingFolder = config.Storage;
        path = config.LastGif;
        SizeConstraints = new() { MinimumSize = new(460, 600), MaximumSize = new(1200, 1600) };
        Size = new(520, 860);
        SizeCondition = Dalamud.Bindings.ImGui.ImGuiCond.FirstUseEver;
        if (!L.NeedsSetup(config.Language)) InitializeStorage();
    }

    string pendingFolder;
    Task<string>? setup;

    void InitializeStorage()
    {
        Task.Run(cache.Trim);
        if (config.Version < 2) working = ImportOld();
    }

    void LanguagePicker(bool first)
    {
        int lang = L.English ? 1 : 0;
        ImGui.SetNextItemWidth(140 * ImGuiHelpers.GlobalScale);
        if (!ImGui.Combo("语言 / Language", ref lang, ["简体中文", "English"], 2)) return;
        bool useDefault = config.Description == L.Description;
        L.English = lang == 1;
        WindowName = L.Title;
        if (first) { failed = false; return; }
        if (useDefault) config.Description = L.Description;
        config.Language = L.English ? "en" : "zh";
        Plugin.Interface.SavePluginConfig(config);
        Say(L.T("已切换为简体中文", "Switched to English."));
    }

    void DrawSetup()
    {
        ImGui.TextUnformatted("欢迎使用粉末 / Welcome to Powder");
        ImGui.Separator();
        if (setup is { } task)
        {
            if (!task.IsCompleted) { ImGui.TextWrapped(L.T("正在检查目录…", "Checking storage...")); return; }
            setup = null;
            if (task.IsCompletedSuccessfully)
            {
                if (config.Description == "幽灵套装 · 图片特效（无音乐）") config.Description = L.Description;
                config.Language = L.English ? "en" : "zh";
                Plugin.Interface.SavePluginConfig(config);
                Say(L.T("选择一张图片开始，建议使用透明背景", "Choose an image to begin. Transparent backgrounds work best."));
                InitializeStorage();
                return;
            }
            Fail(task.Exception!, L.T("无法使用此目录", "Cannot use this folder"));
        }
        LanguagePicker(true);
        ImGui.Spacing();
        ImGui.TextWrapped(L.T("选择图库和缓存位置。更换目录会迁移已有图库，并重新生成缓存。", "Choose a folder for images and cache. Changing folders moves your gallery and rebuilds the cache."));
        ImGui.TextWrapped(pendingFolder.Length == 0 ? Plugin.Interface.GetPluginConfigDirectory() : pendingFolder);
        if (ImGui.Button(L.T("选择文件夹", "Choose folder")))
            dialogs.OpenFolderDialog(L.T("选择图库和缓存的位置", "Choose a gallery and cache folder"), (ok, folder) =>
            {
                if (ok) { pendingFolder = Storage.Folder(folder); failed = false; }
            });
        ImGui.SameLine();
        if (ImGui.Button(L.T("恢复默认位置", "Use default"))) { pendingFolder = ""; failed = false; }
        ImGui.Spacing();
        if (ImGui.Button(L.T("保存并开始", "Save and start"))) setup = MoveStorage(pendingFolder);
        if (failed) ImGui.TextWrapped(status);
    }

    // 旧版本装过的 GIF 还在原处的，放进图库
    async Task<string> ImportOld()
    {
        var found = await Task.Run(() => config.Mods.Select(m => m.Source).Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).ToList()
            .Select(f => { try { return (Path.GetFileNameWithoutExtension(f), File: gallery.Import(f)); } catch (Exception e) { Plugin.Log.Warning(e, L.T("导入图库失败 ", "Gallery import failed: ") + f); return ("", default); } })
            .Where(f => f.Item1.Length > 0).ToList(), closing.Token);
        return await Plugin.Framework.RunOnFrameworkThread(() =>
        {
            foreach (var (title, file) in found) gallery.Remember(file, title, 1, 1, .94f);
            config.Version = 3;
            Plugin.Interface.SavePluginConfig(config);
            return found.Count > 0 ? L.T($"之前用过的 {found.Count} 张 GIF 已放进图库", $"Imported {found.Count} previous GIFs into the gallery.") : status;
        });
    }

    public void Dispose()
    {
        Keep();
        StopPreview();
        closing.Cancel();
        foreach (var layer in layers) layer.Dispose();
    }

    public override void OnClose() { live = false; refreshAt = 0; boxStart = null; StopPreview(); Keep(); Plugin.Interface.SavePluginConfig(config); }

    /// 第一次打开窗口时恢复上次的画面，没有记录就用图库里最近一次的
    void Reopen()
    {
        if (restored) return;
        restored = true;
        if (config.Scene is { } scene)
        {
            Show(scene.Name, scene.Layers, true, scene.Audio, scene.Target);
            Single(Math.Clamp(scene.Selected, 0, Math.Max(0, layers.Count - 1)));
            current = gallery.Items.FirstOrDefault(i => (i.Target ?? Carrier.Ghost) == target && i.Name == scene.Name && i.Audio == scene.Audio && i.Parts().Select(Of).SequenceEqual(scene.Layers));
        }
        else if (gallery.Items.Count > 0) Open(gallery.Items[0]);
        CleanProjects();
    }

    /// 画面有变化就存盘，这样重载插件、登出或游戏意外退出后都能恢复
    void Keep()
    {
        if (!restored) return;
        var now = new Scene { Target = target, Audio = audio, Name = name, Selected = selected, Layers = layers.ConvertAll(l => l.Spec) };
        if (now.Same(config.Scene)) return;
        config.Scene = now;
        Plugin.Interface.SavePluginConfig(config);
    }

    void Say(string text, bool error = false) { status = text; failed = error; }

    // 增减或更换图片后，画面不再对应图库里的条目
    void Changed() { current = null; applyWhenLoaded = false; }

    void Load(Layer layer, bool keep = false) => layer.Load(1024 << config.Quality, gallery, cache, keep, closing.Token);

    static string Tidy(string file) => file.Trim().Trim('"');

    bool Exists(string file, bool rememberPath = true)
    {
        if (File.Exists(file))
        {
            if (rememberPath) path = config.LastGif = file;
            return true;
        }
        Say(L.T("找不到文件  ", "File not found: ") + file, true);
        return false;
    }

    /// 更换选中的图，位置和参数不变
    void Replace(string file)
    {
        file = Tidy(file);
        if (Chosen is not { } layer) { Add([file]); return; }
        if (!Exists(file)) return;
        if (layers.Count == 1) name = Path.GetFileNameWithoutExtension(file);
        layer.Source = file;
        Load(layer);
        Changed();
    }

    void Add(IEnumerable<string> files, bool rememberPath = true, bool spatial = false)
    {
        foreach (var file in files.Select(Tidy))
        {
            if (!Exists(file, rememberPath)) continue;
            Spec next = Chosen is { } like ? new(file, 1, like.Size, 0, like.Height, like.Brightness) { Spatial = like.Spatial } : new(file, config.Speed, config.Size, 0, config.Height, config.Brightness);
            Append(next with { Spatial = next.Spatial with { Fixed = spatial || next.Spatial.Fixed, Group = 0 } });
            if (layers.Count == 1) name = Path.GetFileNameWithoutExtension(file);
        }
    }

    /// 加一张图，放在现有图片较空的一侧
    void Append(Spec spec)
    {
        if (layers.Count >= Package.MaxPieces) { Say(L.T($"最多放 {Package.MaxPieces} 张图", $"Use up to {Package.MaxPieces} images."), true); return; }
        var layer = new Layer(spec);
        if (layers.Count > 0)
        {
            float left = layers.Min(l => l.X - l.Box.Size.X / 2), right = layers.Max(l => l.X + l.Box.Size.X / 2);
            layer.X = Math.Clamp(right <= -left ? right + spec.Size + .1f : left - spec.Size - .1f, -Far, Far);
        }
        frameScene = true;
        layers.Add(layer);
        Single(layers.Count - 1);
        Load(layer);
        Changed();
    }

    void Remove(Layer layer)
    {
        (gesture, drag, boxStart) = (null, null, null);
        layers.Remove(layer);
        layer.Dispose();
        Single(Math.Max(0, Math.Min(selected, layers.Count - 1)));
        Changed();
    }

    Spec Of(GalleryItem i) => new(gallery.Source(i), i.Speed, i.Size, i.X, i.Height, i.Brightness) { Spatial = i.Spatial };

    /// 用图库里的条目换掉整个画面
    void Open(GalleryItem item)
    {
        if (current == null && (layers.Count > 1 || audio != null || target != Carrier.Ghost || layers.Any(l => l.Spatial != Placement.Default)))
            previous = (name, layers.ConvertAll(l => l.Spec), audio, target);
        Show(item.Name, item.Parts().Select(Of), true, item.Audio, item.Target ?? Carrier.Ghost);
        current = item;
    }

    void Show(string title, IEnumerable<Spec> specs, bool keep, SoundTrack? track, Carrier carrier)
    {
        StopPreview();
        audio = track;
        target = carrier;
        targetGroup = carrier.Pet ? 1 : 0;
        (frameScene, gesture, drag) = (true, null, null);
        var made = specs.Take(Package.MaxPieces).Select(s => new Layer(s)).ToList();
        foreach (var layer in layers) layer.Dispose();
        layers.Clear();
        layers.AddRange(made);
        name = title;
        boxStart = null;
        Single(0);
        Changed();
        foreach (var layer in layers) Load(layer, keep);
    }

    void Poll()
    {
        foreach (var layer in layers)
        {
            if (!layer.Poll()) continue;
            clock.Restart();
            Hint(layer);
        }
        if (preview?.Playback is { IsCompleted: true } playback)
        {
            StopPreview();
            if (playback.Exception != null) Fail(playback.Exception, L.T("试听失败", "Preview failed"));
        }
        if (applyWhenLoaded && !Loading && working == null)
        {
            applyWhenLoaded = false;
            if (Ready) Apply();
        }
        if (working is { IsCompleted: true } job)
        {
            working = null;
            if (job.IsCompletedSuccessfully) Say(job.Result);
            else if (!job.IsCanceled) Fail(job.Exception!, L.T("操作未完成", "Operation failed"));
        }
    }

    void Hint(Layer layer)
    {
        var text = layer.Hint();
        if (text.Length > 0 && layers.Count > 1) text = L.T($"图 {layers.IndexOf(layer) + 1}：{text}", $"Image {layers.IndexOf(layer) + 1}: {text}");
        Say(text.Length > 0 ? text : L.T("在预览里拖动图片可以调整位置，比例与游戏内一致", "Drag an image in the preview to position it at in-game scale."), layer.Error != null);
    }

    void Fail(AggregateException e, string what)
    {
        Plugin.Log.Error(e, what);
        var shown = e.InnerExceptions[0];
        Say(what + "  " + (shown is OutOfMemoryException ? L.T("内存不足", "Out of memory") : shown.Message), true);
    }

    public override void Draw()
    {
        if (L.NeedsSetup(config.Language))
        {
            dialogs.Draw();
            DrawSetup();
            return;
        }
        Reopen();
        Poll();
        if (Environment.TickCount64 >= nextSave && drag == null && gesture == null)
        {
            nextSave = Environment.TickCount64 + 2000;
            Keep();
        }
        dialogs.Draw();
        using (ImRaii.Disabled(working != null || Loading)) LanguagePicker(false);
        EditBar();
        using (var tabs = ImRaii.TabBar("tabs"))
        {
            if (tabs)
            {
                using (var tab = ImRaii.TabItem(L.T("动图", "Editor")))
                    if (tab) using (ImRaii.Disabled(working != null)) DrawEditor();
                using (var tab = ImRaii.TabItem(L.T("3D 摆放###layout", "3D Layout###layout")))
                    if (tab) using (ImRaii.Disabled(working != null)) DrawSpatial();
                using (var tab = ImRaii.TabItem(L.T("特效###effects", "Effects###effects")))
                    if (tab) using (ImRaii.Disabled(working != null)) DrawEffects();
                using (var tab = ImRaii.TabItem(L.T("载体###targets", "Target###targets")))
                    if (tab) using (ImRaii.Disabled(working != null)) DrawTargets();
                using (var tab = ImRaii.TabItem(L.T($"图库 ({gallery.Items.Count})###gallery", $"Gallery ({gallery.Items.Count})###gallery")))
                    if (tab) using (ImRaii.Disabled(working != null)) DrawGallery();
            }
        }
        float start = ImGui.GetCursorPosY();
        ImGui.Separator();
        DrawActions();
        DrawWear();
        using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudRed, failed))
            ImGui.TextWrapped(Loading ? L.T($"正在生成图集  {layers.Sum(l => l.Loading ? l.Percent : 100) / layers.Count}%", $"Building atlas  {layers.Sum(l => l.Loading ? l.Percent : 100) / layers.Count}%") : working != null ? L.T("正在写入…", "Writing...") : status);
        using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudGrey))
            ImGui.TextWrapped(TargetHint());
        footer = ImGui.GetCursorPosY() - start;
    }

    // 窗口剩余高度，扣掉底部操作区
    float Room() => ImGui.GetContentRegionAvail().Y - footer - ImGui.GetStyle().ItemSpacing.Y;

    void DrawEditor()
    {
        DrawSource();
        if (layers.Count > 1) ImGui.Checkbox(L.T("框选", "Box select"), ref boxMode);
        DrawLayers();
        float height = Math.Clamp(Room() - options, 180 * ImGuiHelpers.GlobalScale, 520 * ImGuiHelpers.GlobalScale);
        float start = ImGui.GetCursorPosY() + height;
        if (layers.Any(l => l.Spatial.Fixed || l.Spatial.Fx.Motion || l.Spatial.Fx.Emitting))
        {
            DrawSpatialCanvas(height);
            ImGui.TextDisabled(L.T("在「3D 摆放」页调整空间位置和朝向。", "Open 3D Layout to edit position and orientation."));
        }
        else DrawPreview(height);
        DrawOptions();
        options = ImGui.GetCursorPosY() - start;
    }

    void DrawGallery()
    {
        StopPreview();
        float ui = ImGuiHelpers.GlobalScale;
        using (var child = ImRaii.Child("gallery", new(0, Math.Max(200 * ui, Room() - ImGui.GetTextLineHeightWithSpacing()))))
        {
            if (child)
            {
                if (gallery.Items.Count == 0) ImGui.TextWrapped(L.T("还没有图片。应用到角色或导出 PMP 后，图片会自动存到这里。", "Images appear here after you apply them or export a PMP."));
                float side = 104 * ui, gap = ImGui.GetStyle().ItemSpacing.X, line = ImGui.GetTextLineHeight();
                int columns = Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + gap) / (side + gap)));
                GalleryItem? removed = null;
                for (int i = 0; i < gallery.Items.Count; i++)
                {
                    var item = gallery.Items[i];
                    using var id = ImRaii.PushId(i);
                    if (i % columns != 0) ImGui.SameLine();
                    var at = ImGui.GetCursorScreenPos();
                    bool clicked = ImGui.InvisibleButton("item", new(side, side + line + 4 * ui));
                    bool hovered = ImGui.IsItemHovered();
                    var draw = ImGui.GetWindowDrawList();
                    var parts = item.Parts();
                    bool open = current == item;
                    draw.AddRectFilled(at, at + new Vector2(side), hovered ? 0xFF4A433Cu : 0xFF2A2622u, 6);
                    // 缩略图是正方形，正好对应面片。多张图按摆放的位置和宽高缩放画。
                    static Vector2 Extent(GalleryItem p) => new Vector2(p.Size) * (p.Spatial ?? Placement.Default).Stretch;
                    var low = new Vector2(parts.Min(p => p.X - Extent(p).X), parts.Min(p => -p.Height - Extent(p).Y));
                    var span = new Vector2(parts.Max(p => p.X + Extent(p).X), parts.Max(p => -p.Height + Extent(p).Y)) - low;
                    float fit = side / Math.Max(.01f, Math.Max(span.X, span.Y));
                    var corner = at + (new Vector2(side) - span * fit) / 2;
                    foreach (var p in parts)
                    {
                        var ext = Extent(p);
                        var from = corner + (new Vector2(p.X - ext.X, -p.Height - ext.Y) - low) * fit;
                        draw.AddImage(Plugin.Textures.GetFromFile(gallery.Thumb(p.Hash)).GetWrapOrEmpty().Handle, from, from + 2 * ext * fit);
                    }
                    bool has3d = parts.Any(p => (p.Spatial ?? Placement.Default).Fixed);
                    bool hasEmit = parts.Any(p => (p.Spatial ?? Placement.Default).Fx?.Emitting == true);
                    if (hasEmit) draw.AddText(at + new Vector2(4, 2) * ui, Highlight, "FX");
                    else if (has3d) draw.AddText(at + new Vector2(4, 2) * ui, Highlight, "3D");
                    if (open) draw.AddRect(at, at + new Vector2(side), 0xFF4FC3FF, 6, ImDrawFlags.None, 2 * ui);
                    draw.PushClipRect(at + new Vector2(0, side), at + new Vector2(side, side + line + 4 * ui), true);
                    draw.AddText(at + new Vector2(2 * ui, side + 2 * ui), 0xFFDDDDDD, (item.Audio == null ? "" : "♪ ") + item.Name);
                    draw.PopClipRect();

                    if (clicked && !open) Open(item);
                    if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) Switch(item);
                    if (hovered) ImGui.SetTooltip((has3d ? "3D · " : "") + (item.Target ?? Carrier.Ghost).Label + "\n" + (item.Audio == null ? "" : $"♪ {item.Audio.Name}   {item.Audio.Volume:P0}\n") + (L.English ? $"{item.Name}\n{(parts.Count > 1 ? $"{parts.Count} images" : $"Speed {item.Speed:0.##}   Size {item.Size:0.##}   Height {item.Height:0.##} m   Brightness {item.Brightness:0.##}")}\n{item.LastUsed:yyyy-MM-dd HH:mm}   {parts.DistinctBy(p => p.Hash).Sum(p => p.Bytes) / 1048576d:0.0} MB\nClick to preview, double-click to apply, right-click for options" : $"{item.Name}\n{(parts.Count > 1 ? $"{parts.Count} 张图" : $"速度 {item.Speed:0.##}   大小 {item.Size:0.##}   高度 {item.Height:0.##} 米   亮度 {item.Brightness:0.##}")}\n{item.LastUsed:yyyy-MM-dd HH:mm}   {parts.DistinctBy(p => p.Hash).Sum(p => p.Bytes) / 1048576d:0.0} MB\n单击预览，双击应用到载体，右键更多"));
                    using var menu = ImRaii.ContextPopupItem("menu");
                    if (!menu) continue;
                    if (ImGui.MenuItem(L.T("应用到载体", "Apply to target"))) Switch(item);
                    if (ImGui.MenuItem(L.T("加到当前画面", "Add to scene"))) foreach (var p in parts) Append(Of(p));
                    if (ImGui.MenuItem(L.T("从图库移除", "Remove from gallery"))) removed = item;
                }
                if (removed != null)
                {
                    if (audio != null && removed.Audio?.Source == audio.Source) StopPreview();
                    var gone = gallery.Remove(removed);
                    ResetHistory();
                    if (audio != null && removed.Audio?.Source == audio.Source && !File.Exists(gallery.AudioPath(audio))) audio = null;
                    if (previous is { Audio: { } prevAudio } lastAudio && removed.Audio?.Source == prevAudio.Source && !File.Exists(gallery.AudioPath(prevAudio)))
                        previous = (lastAudio.Name, lastAudio.Layers, null, lastAudio.Target);
                    if (current == removed) current = null;
                    if (gone.Count > 0)
                    {
                        var deleted = gone.ToHashSet(StringComparer.OrdinalIgnoreCase);
                        bool Missing(string source) => gallery.Contains(source) && deleted.Contains(gallery.Hash(source));
                        foreach (var l in layers.Where(l => Missing(l.Source)).ToList()) Remove(l);
                        if (previous is { } prev)
                        {
                            var kept = prev.Layers.Where(l => !Missing(l.Source)).ToList();
                            previous = kept.Count > 0 ? (prev.Name, kept, prev.Audio, prev.Target) : null;
                        }
                        Keep();
                    }
                    Task.Run(() => gone.ForEach(cache.Remove));
                    Plugin.Interface.SavePluginConfig(config);
                    Say(L.T("已从图库移除  ", "Removed from gallery: ") + removed.Name + L.T("，原来的文件不受影响", ". Original file kept."));
                }
            }
        }
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled(L.T($"{gallery.Items.Count} 项   原图 {gallery.Bytes / 1048576d:0.0} MB   切图缓存 {cache.Size / 1048576d:0.0} MB", $"{gallery.Items.Count} items   Images {gallery.Bytes / 1048576d:0.0} MB   Cache {cache.Size / 1048576d:0.0} MB"));
        ImGui.SameLine();
        if (ImGui.Button(L.T("存储设置", "Storage"))) ImGui.OpenPopup("storage");
        if (previous is { } last)
        {
            ImGui.SameLine();
            if (ImGui.Button(L.T("返回之前的画面", "Restore last scene"))) { previous = null; Show(last.Name, last.Layers, false, last.Audio, last.Target); }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T($"刚才摆好的 {last.Layers.Count} 张图还没有保存到图库", $"Your previous scene with {last.Layers.Count} images is unsaved."));
        }
        using var popup = ImRaii.Popup("storage");
        if (popup) DrawStorage();
    }

    static readonly int[] Limits = [0, 256, 512, 1024, 2048, 5120];

    void DrawStorage()
    {
        ImGui.TextUnformatted(L.T("图库和缓存的位置", "Gallery and cache folder"));
        ImGui.TextDisabled(StorageRoot());
        using (ImRaii.Disabled(Loading))
        {
            if (ImGui.Button(L.T("更改位置", "Change folder")))
            {
                dialogs.OpenFolderDialog(L.T("选择图库和缓存的位置", "Choose a gallery and cache folder"), (ok, folder) =>
                {
                    if (!ok || working != null) return;
                    // 单独放一个子目录，不和用户的其他文件混在一起
                    working = MoveStorage(Storage.Folder(folder));
                });
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            using (ImRaii.Disabled(config.Storage.Length == 0))
                if (ImGui.Button(L.T("恢复默认位置", "Use default"))) { working = MoveStorage(""); ImGui.CloseCurrentPopup(); }
        }
        ImGui.SameLine();
        if (ImGui.Button(L.T("打开文件夹", "Open folder")))
        {
            if (Directory.Exists(StorageRoot())) Dalamud.Utility.Util.OpenLink(StorageRoot());
            else Say(L.T("文件夹还没有创建，或所在磁盘没有连接", "Folder missing or drive disconnected."), true);
        }
        ImGui.Separator();
        int chosen = Math.Max(0, Array.IndexOf(Limits, config.CacheLimit));
        ImGui.SetNextItemWidth(130 * ImGuiHelpers.GlobalScale);
        if (ImGui.Combo(L.T("切图缓存上限", "Cache limit"), ref chosen, [L.T("不使用", "Off"), "256 MB", "512 MB", "1 GB", "2 GB", "5 GB"], Limits.Length))
        {
            long bytes = (config.CacheLimit = Limits[chosen]) * 1048576L;
            Plugin.Interface.SavePluginConfig(config);
            Task.Run(() => cache.SetLimit(bytes));
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("超过上限时自动删除最久没用的，下次用到会重新切图", "Older entries are cleared first and rebuilt as needed."));
        ImGui.SameLine();
        if (ImGui.Button(L.T("清空缓存", "Clear cache"))) Task.Run(cache.Clear);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("只清切图结果，图库里的图片不受影响", "Keeps all gallery images."));
    }

    string StorageRoot() => Path.GetDirectoryName(gallery.Folder)!;

    /// 先复制，再切换，最后清理旧位置。中途失败仍用旧位置。
    async Task<string> MoveStorage(string storage)
    {
        var root = storage.Length > 0 ? storage : Plugin.Interface.GetPluginConfigDirectory();
        if (penumbra.Contains(root)) throw new InvalidOperationException(L.T("不能放在 Penumbra 的模组目录里，会被当成模组。请另选一个文件夹。", "Choose a folder outside the Penumbra mod directory."));
        await Task.Run(() => Storage.Check(root));
        if (Path.GetFullPath(root).Equals(StorageRoot(), StringComparison.OrdinalIgnoreCase)) return L.T("已经在使用这个位置", "Already using this location.");
        StopPreview();
        var dest = Path.Combine(root, "gallery");
        await Task.Run(() => gallery.CopyTo(dest));
        var old = await Plugin.Framework.RunOnFrameworkThread(() =>
        {
            var inside = layers.Where(l => gallery.Contains(l.Source)).ToList();
            var from = gallery.Use(dest);
            foreach (var layer in inside) layer.Source = Path.Combine(gallery.Folder, Path.GetFileName(layer.Source));
            if (previous is { } last) previous = (last.Name, last.Layers.ConvertAll(l => l with { Source = Storage.Relocate(l.Source, from, dest) }), last.Audio, last.Target);
            ResetHistory();
            if (config.Scene != null)
                config.Scene.Layers = config.Scene.Layers.ConvertAll(l => l with { Source = Storage.Relocate(l.Source, from, dest) });
            config.LastGif = Storage.Relocate(config.LastGif, from, dest);
            path = Storage.Relocate(path, from, dest);
            config.Storage = storage;
            Plugin.Interface.SavePluginConfig(config);
            return from;
        });
        await Task.Run(() =>
        {
            gallery.Leave(old);
            cache.Move(Path.Combine(root, "cache"));
        });
        return L.T("图库和缓存已移到  ", "Moved gallery and cache to ") + root;
    }

    void Switch(GalleryItem item)
    {
        // 双击的第一下已经开始载入，不重复载入
        if (current != item) Open(item);
        applyWhenLoaded = true;
    }

    async Task<string> PasteImage(bool spatial)
    {
        var stored = await ClipboardImage.Read(gallery, closing.Token);
        return await Plugin.Framework.RunOnFrameworkThread(() =>
        {
            closing.Token.ThrowIfCancellationRequested();
            var source = gallery.Source(stored.Hash, stored.Extension);
            var title = L.T("剪切板 ", "Clipboard ") + stored.Hash[..8];
            var saved = gallery.Items.FirstOrDefault(i => (i.Target ?? Carrier.Ghost) == target && i.Audio == null && i.Layers.Count == 0 && i.Hash == stored.Hash);
            if (saved == null)
            {
                gallery.Remember(stored, title, config.Speed, config.Size, config.Height, config.Brightness, target);
                Plugin.Interface.SavePluginConfig(config);
            }
            Add([source], false, spatial);
            if (layers.Count == 1) name = saved?.Name ?? title;
            Keep();
            return L.T("已从剪切板添加图片", "Added image from clipboard.");
        });
    }

    void DrawSource(bool spatial = false)
    {
        void Pick(string title, int count, Action<List<string>> use)
        {
            var folder = Path.GetDirectoryName(config.LastGif);
            dialogs.OpenFileDialog(title, L.T("图片{.gif,.apng,.png,.jpg,.jpeg,.jfif}", "Images{.gif,.apng,.png,.jpg,.jpeg,.jfif}"), (ok, files) => { if (ok && files.Count > 0 && working == null) use(files); },
                count, Directory.Exists(folder) ? folder : null);
        }
        if (!spatial)
        {
            if (ImGui.Button(L.T("选择图片", "Choose image"))) Pick(L.T("选择图片", "Choose image"), 1, files => Replace(files[0]));
            if (layers.Count > 0 && ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("更换选中的图，位置和参数不变", "Replace the selected image and keep its position and settings."));
            ImGui.SameLine();
        }
        using (ImRaii.Disabled(layers.Count >= Package.MaxPieces))
            if (ImGui.Button(L.T("添加图片", "Add images"))) Pick(L.T("添加图片，可多选", "Add one or more images"), 0, files => Add(files, spatial: spatial));
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(L.T($"在同一个画面里再放一张，最多 {Package.MaxPieces} 张。\n图库里的图可以右键「加到当前画面」。", $"Use up to {Package.MaxPieces} images per scene.\nRight-click a gallery item to add it."));
        ImGui.SameLine();
        bool full = layers.Count >= Package.MaxPieces;
        var io = ImGui.GetIO();
        bool paste = ImGui.IsWindowFocused() && !ImGui.IsAnyItemActive() && !io.WantTextInput &&
                     io.KeyCtrl && !io.KeyAlt && !io.KeyShift && ImGui.IsKeyPressed(ImGuiKey.V, false);
        using (ImRaii.Disabled(full))
            if ((ImGui.Button(L.T("从剪切板导入", "Import from clipboard")) || paste) && !full && working == null)
                working = PasteImage(spatial);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(full ? L.T("图片数量已达上限", "Image limit reached.") :
                L.T("Ctrl+V 添加剪切板图片并保存到图库。动图请复制原文件。", "Ctrl+V adds an image and saves it to the gallery. Copy the original file for animation."));
        if (spatial) return;
        ImGui.SetNextItemWidth(-ImGui.CalcTextSize(L.T("载入", "Load")).X - ImGui.GetStyle().FramePadding.X * 2 - ImGui.GetStyle().ItemSpacing.X);
        bool enter = ImGui.InputTextWithHint("##path", L.T("也可以粘贴文件路径", "Or paste a file path"), ref path, 1024, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        if ((ImGui.Button(L.T("载入", "Load")) || enter) && path.Trim().Length > 0) Replace(path);
    }

    void DrawLayers()
    {
        if (layers.Count < 2) return;
        if (ImGui.GetIO().KeyCtrl && Shortcut(ImGuiKey.A)) group.UnionWith(layers);
        SelectionBar();
        for (int i = 0; i < layers.Count; i++)
        {
            using var id = ImRaii.PushId(i);
            using (ImRaii.PushColor(ImGuiCol.Button, i == selected ? ImGui.GetColorU32(ImGuiCol.ButtonActive) : 0xFF735738u, Marked(i)))
                if (ImGui.Button(L.T($"图 {i + 1}", $"#{i + 1}"))) { PickLayer(i, false); Hint(layers[selected]); }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(Path.GetFileName(layers[i].Source));
            if (ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X - ImGui.GetItemRectMax().X > 85 * ImGuiHelpers.GlobalScale) ImGui.SameLine();
        }
        if (ImGui.Button(L.T("移除", "Remove")))
            foreach (var item in Selection.ToArray()) Remove(item);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("移除选中图片，保留原文件。", "Remove selected images. Original files are kept."));
    }

    /// 左右和高度的调节范围，米
    const float Far = 6, Low = -1, High = 6;

    void DrawPreview(float tall)
    {
        float ui = ImGuiHelpers.GlobalScale;
        var area = new Vector2(ImGui.GetContentRegionAvail().X, tall);
        var corner = ImGui.GetCursorScreenPos();
        var figure = Figure.All[Math.Clamp(config.Figure, 0, Figure.All.Length - 1)];
        var stage = drag?.Stage ?? Stage.Fit(area, layers.ConvertAll(l => l.Box), figure);

        ImGui.InvisibleButton("stage", area);
        var mouse = ImGui.GetMousePos();
        bool Inside(Layer l) { var p = mouse - corner; var (a, b) = (stage.Min(l.Box), stage.Max(l.Box)); return p.X >= a.X && p.Y >= a.Y && p.X <= b.X && p.Y <= b.Y; }
        // 重叠时优先选中的，其次是画在上面的
        var under = Chosen is { } c && Inside(c) ? c : layers.FindLast(Inside);
        if (ImGui.IsItemActivated() && (boxMode || under == null))
        {
            boxStart = mouse;
            extendBox = ImGui.GetIO().KeyCtrl || ImGui.GetIO().KeyShift;
        }
        else if (ImGui.IsItemActivated() && under != null)
        {
            if (PickLayer(layers.IndexOf(under), true))
                drag = (stage, under, mouse, under.X, under.Height);
        }
        if (!ImGui.IsItemActive()) drag = null;
        if (drag is { } d && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
        {
            var move = (mouse - d.Mouse) / stage.Scale;
            float x = Math.Clamp(d.X + move.X, -Far, Far);
            float h = Math.Clamp(d.Height - move.Y, Low, High);
            if (Math.Abs(x) < 6 * ui / stage.Scale) x = 0; // 靠近正中时吸附
            if (x != d.Layer.X || h != d.Layer.Height)
            {
                var old = d.Layer.Center;
                (d.Layer.X, d.Layer.Height) = (x, h);
                TransformOthers(d.Layer, old, d.Layer.Size, d.Layer.Spatial);
                Changed();
            }
        }
        if (drag != null || under != null && ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);

        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(corner, corner + area, true);
        draw.AddRectFilled(corner, corner + area, 0xFF2A2622, 6);

        // 每米一条刻度
        for (int m = 1; stage.Origin.Y - m * stage.Scale > 0; m++)
        {
            float y = corner.Y + stage.Origin.Y - m * stage.Scale;
            draw.AddLine(new(corner.X, y), new(corner.X + area.X, y), 0x30FFFFFF);
            draw.AddText(new(corner.X + 4 * ui, y), 0x90FFFFFF, L.T($"{m} 米", $"{m} m"));
        }

        void Person(uint tint)
        {
            var wrap = Plugin.Textures.GetFromManifestResource(typeof(MainWindow).Assembly, $"PowderGif.{figure.File}.png").GetWrapOrEmpty();
            draw.AddImage(wrap.Handle, corner + stage.FigureMin, corner + stage.FigureMax, Vector2.Zero, Vector2.One, tint);
        }
        if (!config.FigureFront || layers.Count == 0) Person(0xFFC8BEB4);
        foreach (var l in layers)
        {
            if (CurrentFrame(l) is { } f)
                draw.AddImage(f.Handle, corner + stage.Min(l.Box), corner + stage.Max(l.Box), f.Min, f.Max, f.Tint);
        }
        if (config.FigureFront && layers.Count > 0) Person(0x80FFFFFF);

        // 地面以下在游戏里会被地板挡住
        float ground = corner.Y + stage.Origin.Y;
        draw.AddRectFilled(new(corner.X, ground), corner + area, 0xC0141210);
        draw.AddLine(new(corner.X, ground), new(corner.X + area.X, ground), 0xFF8C8278, 2 * ui);
        for (int i = 0; i < layers.Count; i++)
        {
            var (from, to) = (corner + stage.Min(layers[i].Box), corner + stage.Max(layers[i].Box));
            draw.AddRect(from, to, Marked(i) ? 0xFF4FC3FF : 0x60FFFFFF, 0, ImDrawFlags.None, 1.5f * ui);
            if (layers.Count > 1) draw.AddText(from + new Vector2(4, 2) * ui, i == selected ? 0xFF4FC3FF : 0xB0FFFFFF, $"{i + 1}");
        }
        if (boxStart != null)
            BoxSelect(mouse, (i, min, max) =>
            {
                var lo = corner + stage.Min(layers[i].Box);
                var hi = corner + stage.Max(layers[i].Box);
                return lo.X >= min.X && lo.Y >= min.Y && hi.X <= max.X && hi.Y <= max.Y;
            });
        draw.PopClipRect();

        var box = Chosen?.Box;
        var label = layers.Count > 1 ? L.T($"图 {selected + 1}", $"#{selected + 1}") : L.T("图片", "Image");
        var unit = L.T("米", "m");
        ImGui.TextWrapped((box == null ? "" : $"{label}  {box.Size.X:0.00} × {box.Size.Y:0.00} {unit}   ") + $"{figure.Name}  {figure.Height:0.00} {unit}");
        if (box is { Sunk: > .005f })
        {
            ImGui.SameLine();
            using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudOrange))
                ImGui.TextUnformatted(L.T($"   底部 {box.Sunk:0.00} 米在地面以下", $"   {box.Sunk:0.00} m below ground"));
        }
        ImGui.SetNextItemWidth(130 * ui);
        int chosen = Array.IndexOf(Figure.All, figure);
        if (ImGui.Combo(L.T("对比体型", "Body type"), ref chosen, Figure.All.Select(f => f.Name).ToArray(), Figure.All.Length)) config.Figure = chosen;
        ImGui.SameLine();
        bool front = config.FigureFront;
        if (ImGui.Checkbox(L.T("人物显示在前面", "Figure in front"), ref front)) config.FigureFront = front;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("人物轮廓只用来对比大小和位置。实际显示由载体设置决定。", "Reference for scale and position. Visibility depends on the selected target."));
        ImGui.TextDisabled(Chosen is { Sheet: { } sheet, Plan: { } plan }
            ? (L.English ? $"{sheet.Width} × {sheet.Height}   {(sheet.Count == 1 ? "Still" : $"{sheet.Count} frames   {plan.End / 30d / plan.Cycles:0.###} s/loop")}   {(sheet.Parts > 1 ? $"{sheet.Parts} segments × " : "")}{sheet.Side}² atlas   cell {sheet.Inner}²" : $"{sheet.Width} × {sheet.Height}   {(sheet.Count == 1 ? "静态图" : $"{sheet.Count} 帧   {plan.End / 30d / plan.Cycles:0.###} 秒/轮")}   {(sheet.Parts > 1 ? $"{sheet.Parts} 段 × " : "")}{sheet.Side}² 图集   每格 {sheet.Inner}²")
            : L.T("未载入图片", "No image loaded"));
        if (layers.Count < 2) return;
        long memory = layers.Sum(l => l.Memory) >> 20;
        int segments = layers.Sum(l => l.Sheet?.Parts ?? 0);
        bool heavy = memory > 256, many = segments > Package.MaxSegments;
        using (ImRaii.PushColor(ImGuiCol.Text, heavy || many ? ImGuiColors.DalamudOrange : ImGuiColors.DalamudGrey3))
            ImGui.TextWrapped(L.T($"共 {layers.Count} 张   贴图占显存约 {memory} MB", $"{layers.Count} images   ~{memory} MB VRAM") + (many ? L.T($"   合计 {segments} 段，超过上限 {Package.MaxSegments} 段", $"   {segments} segments exceed the {Package.MaxSegments} limit") : heavy ? L.T("，建议把图集上限调低一档", ". Try lowering the atlas limit.") : ""));
    }

    void DrawOptions()
    {
        const ImGuiSliderFlags clamp = ImGuiSliderFlags.AlwaysClamp;
        using var width = ImRaii.ItemWidth(-90 * ImGuiHelpers.GlobalScale);
        ImGui.InputText(L.T("名称", "Name"), ref name, 128);
        using (ImRaii.Disabled(layers.Count == 0)) DrawParameters(Chosen ?? new(new("", config.Speed, config.Size, 0, config.Height, config.Brightness)), clamp);
        int quality = config.Quality;
        if (ImGui.Combo(L.T("图集上限", "Atlas limit"), ref quality, ["1024", "2048", "4096"], 3))
        {
            config.Quality = quality;
            foreach (var l in layers) Load(l);
            QueueRefresh();
        }
        bool enable = config.Enable;
        if (ImGui.Checkbox(L.T("写入后自动启用并重绘", "Enable and redraw after applying"), ref enable)) config.Enable = enable;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("在当前角色的 Penumbra 合集里启用", "Enable in your current Penumbra collection."));

        DrawAudio();
        if (!ImGui.CollapsingHeader(L.T("更多", "More"))) return;
        int priority = config.Priority;
        if (ImGui.InputInt(L.T("优先级", "Priority"), ref priority)) config.Priority = priority;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("其他模组也改了同一载体时，优先级高的生效", "Higher priority wins when other mods affect the same target."));
        string author = config.Author, description = DefaultDescription();
        if (ImGui.InputText(L.T("导出作者", "Author"), ref author, 128)) config.Author = author;
        if (ImGui.InputTextMultiline(L.T("导出描述", "Description"), ref description, 2048, new(0, 48 * ImGuiHelpers.GlobalScale))) config.Description = description;
        if (config.Mods.Count > 0)
        {
            using (ImRaii.Disabled(!ImGui.GetIO().KeyCtrl))
                if (ImGui.Button(L.T($"删除旧版本装的 {config.Mods.Count} 个模组", $"Delete {config.Mods.Count} legacy mods"))) working = penumbra.DeleteOld();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(L.T("现在只用「粉末」一个模组，旧的已自动停用。\n按住 Ctrl 点击，从 Penumbra 和磁盘删除：\n", "Powder uses one mod. Old mods are disabled.\nCtrl-click to remove them from Penumbra and disk:\n") + string.Join("\n", config.Mods.Select(m => m.Directory)));
        }
    }

    void DrawParameters(Layer layer, ImGuiSliderFlags clamp)
    {
        DrawFacing(layer);
        var before = layer.Center;
        float size = layer.Size;
        float speed = layer.Speed;
        if (ImGui.SliderFloat(L.T("速度", "Speed"), ref layer.Speed, .25f, 3, "%.2f ×", clamp)) { layer.Replan(); Hint(layer); Changed(); }
        if (ImGui.SliderFloat(L.T("大小", "Size"), ref layer.Size, .1f, 3, "%.2f ×", clamp)) Changed();
        if (ImGui.SliderFloat(L.T("左右", "X offset"), ref layer.X, -Far, Far, "%.2f m", clamp)) Changed();
        if (!layer.Spatial.Fixed && ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("0 在角色正中，向右为正。始终按你看到的画面左右，转动镜头不会颠倒。", "0 centers the image. Positive values move right, even when rotating the camera."));
        if (ImGui.SliderFloat(L.T("高度", "Height"), ref layer.Height, Low, High, "%.2f m", clamp)) Changed();
        if (before != layer.Center || size != layer.Size) TransformOthers(layer, before, size, layer.Spatial);
        if (speed != layer.Speed)
            foreach (var other in group.Where(l => l != layer)) { other.Speed = layer.Speed; other.Replan(); }
        float brightness = layer.Brightness;
        ImGui.SetNextItemWidth(ImGui.CalcItemWidth() - ImGui.CalcTextSize(L.T("暗处", "Low light")).X - ImGui.GetStyle().FramePadding.X * 2 - ImGui.GetStyle().ItemSpacing.X);
        if (ImGui.SliderFloat("##brightness", ref brightness, .4f, 1.2f, "%.2f ×", clamp)) { layer.Brightness = brightness; Changed(); }
        bool rebuild = ImGui.IsItemDeactivatedAfterEdit();
        ImGui.SameLine();
        if (ImGui.Button(L.T("暗处", "Low light"))) { layer.Brightness = .78f; rebuild = true; Changed(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("夜晚或室内，游戏会把动图提亮约三成，浅色容易发白。\n设为 0.78 可以抵消；白天在室外用 1.00。", "At night or indoors, the game brightens images by about 30%.\nUse 0.78 to compensate or 1.00 in daylight."));
        ImGui.SameLine();
        ImGui.TextUnformatted(L.T("亮度", "Brightness"));
        if (rebuild)
            foreach (var l in Selection)
            {
                l.Brightness = layer.Brightness;
                if (l.Brightness != l.Baked) Load(l);
            }
        if (ImGui.SmallButton(L.T("恢复默认参数", "Reset settings")))
        {
            foreach (var l in Selection)
            {
                (l.Speed, l.Size, l.X, l.Height, l.Brightness) = (1, 1, 0, .94f, 1);
                l.Spatial = Placement.Default with { Group = l.Spatial.Group };
                if (l.Baked != 1) Load(l); else l.Replan();
            }
            Changed();
        }
    }

    void StopPreview()
    {
        preview?.Dispose();
        preview = null;
    }

    void DrawAudio()
    {
        if (ImGui.Button(L.T("选择音频", "Choose audio")))
        {
            dialogs.OpenFileDialog(L.T("选择音频", "Choose audio"),
                L.T("音频", "Audio") + "{.mp3,.wav,.flac,.m4a,.aac,.ogg,.scd}", (ok, files) =>
                {
                    if (!ok || files.Count == 0 || working != null) return;
                    StopPreview();
                    audio = new(files[0], Path.GetFileName(files[0]), audio?.Volume ?? 1, audio?.Loop ?? false);
                    Changed();
                }, 1);
        }
        ImGui.SameLine();
        if (audio is not { } track)
        {
            ImGui.TextDisabled(L.T("可选，每个画面一条音轨", "Optional · One track per scene"));
            return;
        }
        if (ImGui.Button(preview == null ? L.T("试听", "Preview") : L.T("停止试听", "Stop preview")))
        {
            if (preview != null) StopPreview();
            else preview = new AudioPreview(gallery.AudioPath(track), track);
        }
        ImGui.SameLine();
        if (ImGui.Button(L.T("移除音频", "Remove audio")))
        {
            StopPreview();
            audio = null;
            Changed();
            return;
        }
        ImGui.TextWrapped(track.Name);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(gallery.AudioPath(track));
        float level = track.Volume * 100;
        bool repeat = track.Loop;
        ImGui.SetNextItemWidth(135 * ImGuiHelpers.GlobalScale);
        bool edited = ImGui.SliderFloat(L.T("音量", "Volume"), ref level, 0, 100, "%.0f%%", ImGuiSliderFlags.AlwaysClamp);
        ImGui.SameLine();
        edited |= ImGui.Checkbox(L.T("循环播放", "Loop"), ref repeat);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("关闭时每次加载特效只播放一次。重绘可能重新触发。",
            "When off, play once per effect load. Redrawing may restart it."));
        if (!edited) return;
        audio = track with { Volume = level / 100, Loop = repeat };
        if (preview != null) { preview.Volume = audio.Volume; preview.Loop = repeat; }
        Changed();
    }

    void DrawActions()
    {
        using var disabled = ImRaii.Disabled(!Ready || working != null || name.Trim().Length == 0);
        if (ImGui.Button(target.Pet ? L.T("应用到宠物", "Apply to minion") : L.T("应用到角色", "Apply"))) Apply();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("写入 Penumbra 里的「粉末」模组，替换当前的动图", "Replace the current effect in the Powder mod in Penumbra."));
        ImGui.SameLine();
        if (ImGui.Button(L.T("导出 PMP…", "Export PMP...")))
        {
            var title = string.Concat(name.Trim().Split(Path.GetInvalidFileNameChars()));
            dialogs.SaveFileDialog(L.T("导出 PMP", "Export PMP"), L.T("Penumbra 模组{.pmp}", "Penumbra mod{.pmp}"), title.Length == 0 ? L.T("动图", "Animation") : title, ".pmp", (ok, dest) =>
            {
                if (!ok) return;
                if (!dest.EndsWith(".pmp", StringComparison.OrdinalIgnoreCase)) dest += ".pmp";
                Start((p, o) => Task.Run(() => { Package.Save(dest, p, o); return L.T("已保存  ", "Saved: ") + dest; }));
            }, Path.GetDirectoryName(config.LastGif));
        }
    }

    void Apply() => Start((p, o) => penumbra.Apply(p, o, closing.Token));

    void DrawWear()
    {
        if (!target.Pet)
        {
            bool ghost = target.Kind == CarrierKind.Ghost;
            using (ImRaii.Disabled(working != null))
                if (ImGui.Button(ghost ? L.T("穿上幽灵套装", "Wear ghost costume") : L.T("穿上所选服装", "Wear outfit")))
                    working = glamourer.Wear(ghost ? suits.Value : [(target.Id, target.Name)]);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(L.T("通过 Glamourer 临时换上身体装备，不动背包和武具投影", "Temporarily change body gear via Glamourer. Inventory and glamours are untouched."));
            ImGui.SameLine();
        }
        else if (!config.Outfits.ContainsKey(Plugin.Player.ContentId)) return;
        using (ImRaii.Disabled(working != null))
            if (ImGui.Button(L.T("换回原来的装备", "Restore gear"))) working = glamourer.Restore(suits.Value);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(L.T("只换回身体装备，其他外观不变。\n换回使用粉末换装之前的样子；没有记录时，换回角色身上实际穿的装备。", "Restore only the previous body slot.\nWithout a saved outfit, use your equipped gear."));
    }

    void Start(Func<IReadOnlyList<Piece>, Settings, Task<string>> job)
    {
        if (!Ready || working != null) return;
        Record();
        // 下次打开时第一张图沿用这些参数
        (config.Speed, config.Size, config.Height, config.Brightness) = (layers[0].Speed, layers[0].Size, layers[0].Height, layers[0].Brightness);
        Plugin.Interface.SavePluginConfig(config);
        StopPreview();
        refreshAt = 0;
        working = Run([.. layers], name.Trim(), job);
    }

    async Task<string> Run(List<Layer> used, string title, Func<IReadOnlyList<Piece>, Settings, Task<string>> job, bool quick = false)
    {
        // 记下此刻的参数，写入期间界面还能继续调。亮度以图集里实际写入的为准。
        var made = used.ConvertAll(l => (Layer: l, Spec: l.Spec with { Brightness = l.Baked }, Sheet: l.Sheet!, l.Limit));
        // float 先转 decimal，避免 0.94f 变成 0.93999999761581
        static double Exact(float x) => (double)(decimal)x;
        var pieces = made.ConvertAll(m => new Piece(m.Sheet, Exact(m.Spec.Speed), Exact(m.Spec.Size), Exact(m.Spec.Height), Exact(m.Spec.X), m.Spec.Spatial));
        var selectedTarget = target;
        var track = audio;
        var description = DefaultDescription();
        var plan = await ResolveTarget(selectedTarget);
        var sound = track == null ? null : await Task.Run(() =>
            GearSound.Load(gallery.AudioPath(track), track.Volume, closing.Token), closing.Token);
        closing.Token.ThrowIfCancellationRequested();
        var message = await job(pieces, new(title, config.Author.Trim(), description, sound, track?.Loop ?? false, plan));
        if (quick) return message;
        try
        {
            var savedAudio = track == null ? null : await Task.Run(() => gallery.StoreAudio(track));
            var stored = await Task.Run(() => made.ConvertAll(m =>
            {
                var copy = gallery.Import(m.Spec.Source);
                cache.Save(copy.Hash, m.Limit, Exact(m.Spec.Brightness), m.Sheet);
                return new GalleryItem
                {
                    Hash = copy.Hash, Extension = copy.Extension, Bytes = copy.Bytes, Name = Path.GetFileNameWithoutExtension(m.Spec.Source),
                    Speed = m.Spec.Speed, Size = m.Spec.Size, X = m.Spec.X, Height = m.Spec.Height, Brightness = m.Spec.Brightness, Spatial = m.Spec.Spatial,
                };
            }));
            await Plugin.Framework.RunOnFrameworkThread(() =>
            {
                var item = gallery.Remember(title, stored, savedAudio, selectedTarget);
                if (track != null && savedAudio != null) history.Remap(track.Source, savedAudio.Source);
                if (audio == track) audio = savedAudio;
                // 以后都用图库里的副本，原文件移动也不影响
                for (int i = 0; i < made.Count; i++)
                    if (made[i].Layer.Source == made[i].Spec.Source)
                    {
                        history.Remap(made[i].Spec.Source, gallery.Source(stored[i]));
                        made[i].Layer.Source = gallery.Source(stored[i]);
                    }
                if (layers.SequenceEqual(used)) current = item;
                Keep();
                Plugin.Interface.SavePluginConfig(config);
                CleanProjects();
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Plugin.Log.Warning(e, L.T("存入图库失败", "Failed to save to gallery"));
            message += L.T("。没能存入图库：", ". Could not save to gallery: ") + e.Message;
        }
        return message;
    }

    // 模组只写了 e0137 身体装备的变体 1 和 2
    static List<(uint, string)> FindSuits() => Plugin.Data.GetExcelSheet<Item>()
        .Where(i => (i.ModelMain & 0xFFFF) == 137 && (i.ModelMain >> 16 & 0xFFFF) is 1 or 2 && i.EquipSlotCategory.ValueNullable?.Body == 1)
        .Select(i => (i.RowId, i.Name.ToString())).Where(i => i.Item2.Length > 0).ToList();
}
