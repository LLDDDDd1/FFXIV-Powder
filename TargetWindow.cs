using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using System.Numerics;
namespace PowderGif;

sealed partial class MainWindow
{
    Carrier target = Carrier.Ghost;
    Task<CarrierCatalog>? catalog;
    string targetQuery = "";
    int targetGroup;
    int targetPage;
    const int PageSize = 60;
    CarrierChoice[] results = [];
    (string Query, int Group)? lastFilter;

    Task<CarrierCatalog> GetCatalog()
    {
        if (catalog != null) return catalog;
        var game = Plugin.Data.GameData;
        return catalog = Task.Run(() => CarrierCatalog.Load(game, closing.Token), closing.Token);
    }

    async Task<CarrierPlan?> ResolveTarget(Carrier chosen)
    {
        if (chosen.Kind == CarrierKind.Ghost) return null;
        var game = Plugin.Data.GameData;
        var list = await GetCatalog();
        return await Task.Run(() => list.Resolve(game, chosen, closing.Token), closing.Token);
    }

    string DefaultDescription()
    {
        if (config.Description != L.Description) return config.Description;
        if (target.Kind == CarrierKind.Ghost && audio == null) return config.Description;
        return target.Label + (audio == null
            ? L.T(" · 图片特效", " · Image effect")
            : L.T(" · 图片特效与音频", " · Image effect with audio"));
    }

    string TargetHint()
    {
        if (target.Kind == CarrierKind.Ghost)
            return L.T("当前载体：幽灵套装 · 隐藏人物。可在「载体」页选择服装或小宠物。",
                "Ghost costume · Character hidden. Choose clothing or a minion under Target.");
        var prefix = $"{target.Label}  ({target.Code})  ";
        if (target.Pet)
            return prefix + (target.Hide ? L.T("隐藏宠物", "Minion hidden") : L.T("保留宠物", "Minion visible"))
                + L.T(" · 请召唤或重新召唤这只宠物。", " · Summon or resummon this minion.");
        return prefix + (target.Hide ? L.T("隐藏整个人物（同套组共用隐藏规则）", "Hide character (shared set flags)")
            : L.T("保留人物和服装", "Character and clothing visible"));
    }

    void SelectTarget(Carrier value)
    {
        if (target == value) return;
        target = value;
        Changed();
        Keep();
    }

    void DrawTargets()
    {
        StopPreview();
        float ui = ImGuiHelpers.GlobalScale;
        ImGui.TextWrapped(L.T("一个画面使用一个载体。切换载体会保留图片、空间位置和音频。",
            "One target per scene. Switching keeps images, transforms and audio."));
        ImGui.Spacing();
        if (ImGui.Button(L.T("使用幽灵套装", "Use ghost costume"))) SelectTarget(Carrier.Ghost);
        ImGui.SameLine();
        ImGui.TextUnformatted(L.T("当前：", "Selected: ") + target.Label);
        var task = GetCatalog();
        if (!task.IsCompleted)
        {
            ImGui.TextDisabled(L.T("正在读取服装和宠物列表…", "Loading outfits and minions..."));
            return;
        }
        if (!task.IsCompletedSuccessfully)
        {
            ImGui.TextWrapped(task.Exception?.GetBaseException().Message ?? L.T("已取消", "Cancelled"));
            if (ImGui.Button(L.T("重试", "Retry"))) catalog = null;
            return;
        }
        var list = task.Result;
        if (target.Kind != CarrierKind.Ghost)
        {
            bool hide = target.Hide;
            string label = target.Pet ? L.T("隐藏原宠物模型", "Hide original minion") :
                L.T("隐藏整个人物（与幽灵套装相同）", "Hide entire character (like the ghost costume)");
            if (ImGui.Checkbox(label, ref hide)) SelectTarget(target with { Hide = hide });
            if (list.Find(target) is { } info && info.Target.Key == target.Key && info.Target.Variant == target.Variant)
            {
                if (target.Hide && !target.Pet)
                    TargetWarning(L.T($"隐藏规则按套组生效。{target.Key} 共用该规则的身体装备有 {info.Shared} 件，同套组其他部位也可能受影响。",
                        $"Visibility flags are shared by {info.Shared} body items in {target.Key}. Other slots in the same set may also be affected."));
                if (info.Aliases > 1)
                    TargetWarning(L.T($"同模型同变体共 {info.Aliases} 个，特效会一同显示。",
                        $"{info.Aliases} entries share the same model and variant. All will display this effect."));
                if (info.Native != 0)
                {
                    bool replace = target.ReplaceEffect;
                    if (ImGui.Checkbox(L.T("替换原有特效", "Replace native effect"), ref replace))
                        SelectTarget(target with { ReplaceEffect = replace });
                    if (!replace) TargetWarning(L.T("该载体自带特效。需明确勾选后才能应用或导出。",
                        "This target has a built-in effect. Confirm replacement before applying or exporting."));
                }
            }
            else TargetWarning(L.T("此载体已不可用，请重新选择。", "Target unavailable. Select another target."));
        }

        ImGui.Separator();
        ImGui.SetNextItemWidth(143 * ui);
        ImGui.Combo("##targetGroup", ref targetGroup, [L.T("普通服装", "Clothing"), L.T("小宠物", "Minions")], 2);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##targetQuery", L.T("搜索名称、编号或模型", "Name, ID or model"), ref targetQuery, 128);
        bool filterChanged = lastFilter != (targetQuery, targetGroup);
        if (filterChanged)
        {
            lastFilter = (targetQuery, targetGroup);
            var query = targetQuery.Trim();
            results = (targetGroup == 0 ? list.Clothes : list.Pets).Where(c => c.Matches(query)).ToArray();
            targetPage = 0;
        }
        int pages = Math.Max(1, (results.Length + PageSize - 1) / PageSize);
        using (ImRaii.Disabled(targetPage == 0))
            if (ImGui.SmallButton(L.T("上一页", "Prev"))) targetPage--;
        ImGui.SameLine();
        ImGui.TextUnformatted($"{targetPage + 1}/{pages}");
        ImGui.SameLine();
        using (ImRaii.Disabled(targetPage + 1 >= pages))
            if (ImGui.SmallButton(L.T("下一页", "Next"))) targetPage++;
        ImGui.SameLine();
        ImGui.TextDisabled(L.T($"共 {results.Length} 项", $"{results.Length} matches"));
        using var child = ImRaii.Child($"choices{targetGroup}_{targetPage}", new Vector2(0, Math.Max(120 * ui, Room())));
        if (!child) return;
        if (ImGui.IsWindowAppearing() || filterChanged) ImGui.SetScrollY(0);
        foreach (var info in results.Skip(targetPage * PageSize).Take(PageSize))
        {
            var option = info.Target;
            bool selectedTarget = target.Kind == option.Kind && target.Id == option.Id && target.Key == option.Key
                && target.Variant == option.Variant;
            string native = info.Native == 0 ? "" : L.T("  · 自带特效", "  · Native VFX");
            if (ImGui.Selectable($"{option.Name}   {option.Code}{native}##pick{option.Id}", selectedTarget) && !selectedTarget)
                SelectTarget(option);
        }
    }

    static void TargetWarning(string text)
    {
        using var color = ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudOrange);
        ImGui.TextWrapped(text);
    }
}
