using Dalamud.Plugin.Ipc;
using Newtonsoft.Json.Linq;
namespace PowderGif;

/// 通过 Glamourer 临时换身体装备，只改本机显示，与它自己界面里手动换装相同。
sealed class Glamourer(Config config)
{
    const byte Body = 4;
    const ulong Once = 1;
    readonly ICallGateSubscriber<(int, int)> version = Plugin.Interface.GetIpcSubscriber<(int, int)>("Glamourer.ApiVersion.V2");
    readonly ICallGateSubscriber<int, uint, (int, JObject?)> state = Plugin.Interface.GetIpcSubscriber<int, uint, (int, JObject?)>("Glamourer.GetState");
    readonly ICallGateSubscriber<int, byte, ulong, IReadOnlyList<byte>, uint, ulong, int> setItem =
        Plugin.Interface.GetIpcSubscriber<int, byte, ulong, IReadOnlyList<byte>, uint, ulong, int>("Glamourer.SetItem.V3");

    // 主线程上 RunOnFrameworkThread 会直接抛出异常，用 async 包住才会进入任务结果
    public async Task<string> Wear(IReadOnlyList<(uint Id, string Name)> suits) => await Plugin.Framework.RunOnFrameworkThread(() =>
    {
        if (suits.Count == 0) throw new InvalidOperationException(L.T("没有找到幽灵套装，请手动换装。", "Ghost costume unavailable. Change gear manually."));
        var now = Current();
        if (suits.FirstOrDefault(s => s.Id == now.Item) is { Id: > 0 } worn) return L.T("已经穿着  ", "Already wearing: ") + worn.Name;
        Set(suits[0].Id, [0, 0]);
        var me = Plugin.Player.ContentId;
        // A -> B -> C should still restore A. A manual change starts a fresh restore chain.
        if (!config.Outfits.TryGetValue(me, out var original) || original.Worn != now.Item || original.Worn == 0)
            config.Outfits[me] = original = new() { Item = now.Item, Stains = now.Stains };
        original.Worn = suits[0].Id;
        Plugin.Interface.SavePluginConfig(config);
        return L.T("已穿上  ", "Equipped: ") + suits[0].Name;
    });

    /// 换回穿上之前记住的装备。没有记录时，按角色身上实际的装备（含投影和染色）换回。
    public async Task<string> Restore(IReadOnlyList<(uint Id, string Name)> suits) => await Plugin.Framework.RunOnFrameworkThread(() =>
    {
        var now = Current();
        var me = Plugin.Player.ContentId;
        string message;
        // 已经自己换了别的衣服，就不再覆盖
        config.Outfits.TryGetValue(me, out var old);
        if (old is { Worn: > 0 } ? now.Item != old.Worn : suits.All(s => s.Id != now.Item))
            message = L.T("当前穿着已变更，无需换回", "Outfit changed. Nothing to restore.");
        else if (old != null)
        {
            Set(old.Item, old.Stains);
            message = L.T("已换回原来的身体装备", "Restored your previous body gear.");
        }
        else
        {
            var (item, stains) = Equipped();
            if (suits.Any(s => s.Id == item)) throw new InvalidOperationException(L.T("角色身上实际穿的就是幽灵套装，请直接更换装备。", "Your actual gear is a ghost costume. Change it manually."));
            Set(item, stains);
            message = L.T("已换回角色身上实际穿的身体装备", "Restored your equipped body gear.");
        }
        if (config.Outfits.Remove(me)) Plugin.Interface.SavePluginConfig(config);
        return message;
    });

    static (ulong Item, List<byte> Stains) Equipped()
    {
        foreach (var item in Plugin.Inventory.GetInventoryItems(Dalamud.Game.Inventory.GameInventoryType.EquippedItems))
            if (item is { InventorySlot: 3, IsEmpty: false }) // 3 是身体
                return (item.GlamourId != 0 ? item.GlamourId : item.BaseItemId, [.. item.Stains[..2]]);
        throw new InvalidOperationException(L.T("角色身上没有身体装备，请手动换装。", "No body gear equipped. Change gear manually."));
    }

    (ulong Item, List<byte> Stains) Current()
    {
        try
        {
            if (version.InvokeFunc().Item1 != 1) throw new InvalidOperationException(L.T("Glamourer 接口版本不兼容，请手动换装。", "Incompatible Glamourer API. Change gear manually."));
            var (code, json) = state.InvokeFunc(0, 0);
            Check(code);
            var body = json?["Equipment"]?["Body"];
            if (body?["ItemId"] is not { } item) throw new InvalidOperationException(L.T("读取不到当前装备，请手动换装。", "Cannot read your gear. Change it manually."));
            return (item.Value<ulong>(), [body["Stain"]?.Value<byte>() ?? 0, body["Stain2"]?.Value<byte>() ?? 0]);
        }
        catch (Dalamud.Plugin.Ipc.Exceptions.IpcError)
        {
            throw new InvalidOperationException(L.T("未检测到 Glamourer，请确认已安装并启用。", "Install and enable Glamourer first."));
        }
    }

    // 必须是 List：卫月跨插件传参会经过 JSON，byte[] 会变成 Base64 文本而无法还原
    void Set(ulong item, List<byte> stains) => Check(setItem.InvokeFunc(0, Body, item, stains, 0, Once));

    static void Check(int code)
    {
        if (code is 0 or 1) return;
        throw new InvalidOperationException(code switch
        {
            2 => L.T("没有找到角色，请登录后再试。", "Character unavailable. Log in and try again."),
            3 => L.T("当前处于变身状态，不能换装。", "Cannot change gear while transformed."),
            6 => L.T("当前外观被其他插件锁定，请先在 Glamourer 中解锁。", "Another plugin locked your appearance. Unlock it in Glamourer."),
            _ => L.T($"Glamourer 换装失败（{code}）", $"Glamourer could not change gear ({code})."),
        });
    }
}
