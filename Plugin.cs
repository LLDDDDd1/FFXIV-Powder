using Dalamud.Configuration;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
namespace PowderGif;

public sealed class Installed
{
    public string Directory { get; set; } = "";
    public Guid Id { get; set; }
    public string Source { get; set; } = "";
}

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

/// 使用粉末换装之前的身体装备
public sealed class Outfit
{
    public ulong Worn { get; set; }
    public ulong Item { get; set; }
    public List<byte> Stains { get; set; } = [];
}

public sealed class Config : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public string Language { get; set; } = "";
    public string LastGif { get; set; } = "";
    public string Author { get; set; } = "";
    public string Description { get; set; } = "幽灵套装 · 图片特效（无音乐）";
    public float Speed { get; set; } = 1;
    public float Size { get; set; } = 1;
    public float Height { get; set; } = .94f;
    public float Brightness { get; set; } = 1;
    public int Figure { get; set; }
    public bool FigureFront { get; set; } = true;
    public int Quality { get; set; } = 2;
    public bool Enable { get; set; } = true;
    public int Priority { get; set; } = 20;
    /// 反复写入的那一个模组，以及它上次设置的优先级
    public Installed? Mod { get; set; }
    public int? AppliedPriority { get; set; }
    public List<GalleryItem> Gallery { get; set; } = [];
    /// 上次的画面，重载插件或重启游戏后恢复。null 表示还没有记录过。
    public Scene? Scene { get; set; }
    /// 各角色使用粉末换装之前的装备
    public Dictionary<ulong, Outfit> Outfits { get; set; } = [];
    /// 图库和缓存的位置，空为插件配置目录
    public string Storage { get; set; } = "";
    /// 切图缓存上限，MB
    public int CacheLimit { get; set; } = 512;
    /// 0.3 及以前每张 GIF 单独装的模组
    public List<Installed> Mods { get; set; } = [];
}

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface Interface { get; private set; } = null!;
    [PluginService] internal static ICommandManager Commands { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static ITextureProvider Textures { get; private set; } = null!;
    [PluginService] internal static IPlayerState Player { get; private set; } = null!;
    [PluginService] internal static IGameInventory Inventory { get; private set; } = null!;
    [PluginService] internal static IDataManager Data { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    const string Command = "/pgif";
    readonly WindowSystem windows = new("PowderGif");
    readonly MainWindow window;

    public Plugin()
    {
        var config = Interface.GetPluginConfig() as Config ?? new Config();
        L.English = config.Language == "en";
        if (config.Version < 3)
        {
            // 旧版默认优先级是 0，没改过的升到新默认值，下次应用时生效
            if (config.Priority == 0) config.Priority = 20;
            if (config.Version == 2) config.Version = 3; // 更早的版本还要导入图库，由窗口完成后再标记
            Interface.SavePluginConfig(config);
        }
        var root = config.Storage.Length > 0 ? config.Storage : Interface.GetPluginConfigDirectory();
        var gallery = new Gallery(Path.Combine(root, "gallery"), config.Gallery);
        var cache = new Cache(Path.Combine(root, "cache"), config.CacheLimit * 1048576L);
        window = new MainWindow(config, new Penumbra(config), new Glamourer(config), gallery, cache);
        windows.AddWindow(window);
        Commands.AddHandler(Command, new CommandInfo((_, _) => window.Toggle()) { HelpMessage = "打开粉末 / Open Powder" });
        Interface.UiBuilder.Draw += windows.Draw;
        Interface.UiBuilder.OpenMainUi += window.Toggle;
        Interface.UiBuilder.OpenConfigUi += window.Toggle;
    }

    public void Dispose()
    {
        Interface.UiBuilder.Draw -= windows.Draw;
        Interface.UiBuilder.OpenMainUi -= window.Toggle;
        Interface.UiBuilder.OpenConfigUi -= window.Toggle;
        Commands.RemoveHandler(Command);
        windows.RemoveAllWindows();
        window.Dispose();
    }
}
