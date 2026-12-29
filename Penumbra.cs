using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;
namespace PowderGif;

/// 文件读写在后台线程，IPC 一律回到游戏主线程。
sealed class Penumbra(Config config)
{
    readonly ApiVersion version = new(Plugin.Interface);
    readonly GetModDirectory modDirectory = new(Plugin.Interface);
    readonly AddMod addMod = new(Plugin.Interface);
    readonly DeleteMod deleteMod = new(Plugin.Interface);
    readonly ReloadMod reloadMod = new(Plugin.Interface);
    readonly TrySetMod setMod = new(Plugin.Interface);
    readonly TrySetModPriority setPriority = new(Plugin.Interface);
    readonly GetCollectionForObject collectionFor = new(Plugin.Interface);
    readonly RedrawObject redraw = new(Plugin.Interface);

    string Root()
    {
        try
        {
            if (version.Invoke().Breaking != 5) throw new InvalidOperationException(L.T("Penumbra 接口版本不兼容，请改用导出 PMP。", "Incompatible Penumbra API. Export a PMP instead."));
            var root = modDirectory.Invoke();
            if (!Directory.Exists(root)) throw new InvalidOperationException(L.T("Penumbra 尚未设置模组目录。", "Set your mod directory in Penumbra first."));
            return root;
        }
        catch (Dalamud.Plugin.Ipc.Exceptions.IpcError)
        {
            throw new InvalidOperationException(L.T("未检测到 Penumbra，请确认已安装并启用。", "Install and enable Penumbra first."));
        }
    }

    /// 目录在 Penumbra 模组目录里面时，存进去的文件会被当成模组
    public bool Contains(string folder)
    {
        try { return (Path.GetFullPath(folder) + "\\").StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Root())) + "\\", StringComparison.OrdinalIgnoreCase); }
        catch (InvalidOperationException) { return false; }
    }

    /// 始终写入同一个模组。第一次使用，或模组已被删除时新建。
    public async Task<string> Apply(IReadOnlyList<Piece> pieces, Settings s, CancellationToken ct)
    {
        var root = await Plugin.Framework.RunOnFrameworkThread(Root);
        var title = s.Name;
        s = s with { Name = Title, Description = L.T($"当前动图：{title}\n由粉末插件反复写入，请在插件里切换。", $"Current image: {title}\nPowder rewrites this mod. Switch images in the plugin.") };
        var mod = config.Mod;
        var path = mod == null ? "" : Path.Combine(root, mod.Directory);
        bool isNew = mod == null || !await Task.Run(() => Package.Owns(path, mod.Id), ct);
        if (isNew)
        {
            var (dir, id) = await Task.Run(() => Package.Install(root, Title, pieces, s), ct);
            mod = new() { Directory = dir, Id = id };
        }
        else await Task.Run(() => Package.Update(path, mod!.Id, pieces, s), ct);

        var message = await Plugin.Framework.RunOnFrameworkThread(() =>
        {
            ct.ThrowIfCancellationRequested();
            var ec = isNew ? PenumbraApiEc.ModMissing : reloadMod.Invoke(mod!.Directory);
            if (ec == PenumbraApiEc.ModMissing) ec = addMod.Invoke(mod!.Directory);
            Check(ec, L.T("载入模组", "Load mod"));
            config.Mod = mod;
            try { return L.T($"已切换到  {title}", $"Switched to {title}") + Activate(mod!.Directory, isNew); }
            finally { Plugin.Interface.SavePluginConfig(config); }
        });
        if (!isNew) await Task.Run(() => Package.Clean(path), ct);
        return message;
    }
    static string Title => L.T("粉末", "Powder");

    string Activate(string dir, bool isNew)
    {
        if (!config.Enable) return L.T("，请在 Penumbra 中手动启用", ". Enable it manually in Penumbra.");
        var (valid, _, (collection, name)) = collectionFor.Invoke(0);
        if (!valid) return L.T("，登录角色后再到 Penumbra 中启用", ". Log in and enable it in Penumbra.");
        if (collection == Guid.Empty) return L.T("，当前角色没有分配合集，请在 Penumbra 中启用", ". No collection assigned. Enable it in Penumbra.");
        Check(setMod.Invoke(collection, dir, true), L.T("启用模组", "Enable mod"));
        if (isNew || config.AppliedPriority != config.Priority)
        {
            Check(setPriority.Invoke(collection, dir, config.Priority), L.T("设置优先级", "Set priority"));
            config.AppliedPriority = config.Priority;
        }
        foreach (var old in config.Mods) setMod.Invoke(collection, old.Directory, false); // 旧模组改的是同一个特效
        redraw.Invoke(0, RedrawType.Redraw);
        return L.T($"，已在合集「{name}」启用", $". Enabled in collection {name}.");
    }

    /// 删除旧版本装的独立模组。标识对不上的不碰，只从记录里去掉。
    public async Task<string> DeleteOld() => await Plugin.Framework.RunOnFrameworkThread(() =>
    {
        var root = Root();
        int count = 0;
        foreach (var old in config.Mods.ToList())
        {
            if (Package.Owns(Path.Combine(root, old.Directory), old.Id))
            {
                Check(deleteMod.Invoke(old.Directory), L.T("删除模组", "Delete mod"));
                count++;
            }
            config.Mods.Remove(old);
        }
        Plugin.Interface.SavePluginConfig(config);
        return L.T($"已删除 {count} 个旧模组", $"Deleted {count} old mods");
    });

    static void Check(PenumbraApiEc ec, string step)
    {
        if (ec is not (PenumbraApiEc.Success or PenumbraApiEc.NothingChanged))
            throw new InvalidOperationException(L.T($"{step}失败（{ec}）", $"{step} failed ({ec})"));
    }
}
