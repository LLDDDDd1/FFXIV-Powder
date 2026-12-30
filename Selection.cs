using System.Numerics;
using Dalamud.Bindings.ImGui;
namespace PowderGif;

sealed partial class MainWindow
{
    readonly HashSet<Layer> group = [];
    int anchorIndex;
    bool multiple;
    bool Marked(int i) => i == selected || group.Contains(layers[i]);
    IEnumerable<Layer> Selection => layers.Where((_, i) => Marked(i));

    void Single(int index)
    {
        group.Clear();
        selected = anchorIndex = index;
        if (Chosen?.Spatial.Group > 0) ExpandGroups();
    }

    bool PickLayer(int index, bool canvas)
    {
        var io = ImGui.GetIO();
        if (io.KeyShift)
        {
            if (!io.KeyCtrl) group.Clear();
            for (int i = Math.Min(index, anchorIndex); i <= Math.Max(index, anchorIndex); i++)
                group.Add(layers[i]);
            selected = index;
            ExpandGroups();
            return false;
        }
        if (io.KeyCtrl || multiple)
        {
            group.Add(layers[selected]);
            if (group.Count > 1 && group.Contains(layers[index]))
            {
                int id = layers[index].Spatial.Group;
                group.RemoveWhere(l => l == layers[index] || id > 0 && l.Spatial.Group == id);
                if (group.Count == 0) { Single(index); return false; }
                if (!group.Contains(layers[selected])) selected = layers.FindIndex(group.Contains);
            }
            else { group.Add(layers[index]); selected = index; }
            ExpandGroups();
            anchorIndex = selected;
            return false;
        }
        if (canvas && Marked(index) && group.Count > 1) return true;
        Single(index);
        return true;
    }

    void SelectionBar()
    {
        ImGui.Checkbox(L.T("多选", "Multi-select"), ref multiple);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("Ctrl 点选，Shift 连选。以高亮图为中心旋转和缩放。", "Ctrl toggles, Shift selects a range. Rotate and scale around the active image."));
        ImGui.SameLine();
        if (ImGui.SmallButton(L.T("全选", "All"))) group.UnionWith(layers);
        ImGui.SameLine();
        if (ImGui.SmallButton(L.T("仅当前", "Only active"))) { group.Clear(); multiple = false; }
        ImGui.SameLine();
        ImGui.TextDisabled(L.T($"已选 {Selection.Count()} 张", $"{Selection.Count()} selected"));
        if (Selection.Any(l => l.Spatial.Fixed) && Selection.Any(l => !l.Spatial.Fixed))
            ImGui.TextWrapped(L.T("空间旋转仅影响固定图。可统一切换朝向模式。", "3D rotation affects fixed images only. Toggle facing to unify the selection."));
    }

    static TransformState State(Layer l) => new(l.Center, l.Size, l.Spatial);

    void TransformOthers(Layer active, Vector3 oldCenter, float oldSize, Placement oldPose,
        Dictionary<Layer, TransformState>? initial = null)
    {
        if (group.Count < 2) return;
        var start = new TransformState(oldCenter, oldSize, oldPose);
        foreach (var l in group)
        {
            if (l == active) continue;
            var next = (initial?.GetValueOrDefault(l, State(l)) ?? State(l)).Follow(start, State(active));
            l.Spatial = next.Pose;
            l.Size = next.Size;
            Move(l, next.Center);
        }
    }
}
