using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
namespace PowderGif;

sealed partial class MainWindow
{
    bool orthographic, localAxes, boxMode, gridSnap, floorSnap, edgeSnap;
    int pivotMode;
    Vector2? boxStart;
    bool extendBox;

    Vector3 Axis(int i) => localAxes && Chosen is {} l ? Vector3.TransformNormal(Axes[i], l.Spatial.Rotation) : Axes[i];
    Vector3 Pivot(Layer l)
    {
        if (pivotMode == 2) return Vector3.Zero;
        if (pivotMode != 1) return l.Center;
        var points = Selection.Where(i => i.Spatial.Fixed || i.Spatial.Fx.Emitting).Select(i => i.Center).ToArray();
        return points.Length == 0 ? l.Center : points.Aggregate(Vector3.Zero, (a,b) => a+b) / points.Length;
    }

    void ExpandGroups()
    {
        var ids = Selection.Select(l => l.Spatial.Group).Where(id => id > 0).ToHashSet();
        foreach (var l in layers)
            if (ids.Contains(l.Spatial.Group)) group.Add(l);
    }

    int GroupId() => Enumerable.Range(1, Package.MaxPieces+1).First(n => layers.All(l => l.Spatial.Group != n));

    void GroupLayers(bool join)
    {
        int id = join ? GroupId() : 0;
        foreach (var l in Selection) l.Spatial = l.Spatial with { Group = id };
        Changed();
    }

    void Duplicate(bool mirror)
    {
        var originals = Selection.ToArray();
        if (layers.Count + originals.Length > Package.MaxPieces)
        {
            Say(L.T("图层不足，最多 8 张。", "Not enough space. Maximum 8 images."), true);
            return;
        }
        int id = originals.Length > 1 ? GroupId() : 0;
        List<Layer> copies = [];
        foreach (var l in originals)
        {
            var pose = l.Spatial with { Group = id };
            if (mirror) pose = pose with { RY = -pose.RY, RZ = -pose.RZ, FlipX = !pose.FlipX };
            Append(l.Spec with { Spatial = pose });
            layers[^1].X = mirror ? -l.X : Math.Clamp(l.X + .1f, -Far, Far);
            copies.Add(layers[^1]);
        }
        group.UnionWith(copies);
    }

    void SpatialTools()
    {
        var io = ImGui.GetIO();
        if (!io.KeyCtrl && !io.KeyAlt)
        {
            if (Shortcut(ImGuiKey.W)) selectedTool = Tool.Move;
            if (Shortcut(ImGuiKey.E)) selectedTool = Tool.Rotate;
            if (Shortcut(ImGuiKey.R)) selectedTool = Tool.Scale;
        }
        ImGui.Checkbox(L.T("框选", "Box"), ref boxMode);
        ImGui.SameLine();
        ImGui.Checkbox(L.T("正交", "Ortho"), ref orthographic);
        ImGui.SameLine();
        ImGui.Checkbox(L.T("局部轴", "Local"), ref localAxes);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(130 * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        ImGui.Combo("##pivot", ref pivotMode, [L.T("当前图中心","Active"), L.T("整体中心","Group center"), L.T("载体原点","Origin")], 3);
        if (!ImGui.CollapsingHeader(L.T("组合、镜像与吸附", "Groups, mirror and snapping"))) return;
        using (ImRaii.Disabled(Selection.Count() < 2))
            if (ImGui.SmallButton(L.T("组合","Group"))) GroupLayers(true);
        ImGui.SameLine();
        if (ImGui.SmallButton(L.T("解组","Ungroup"))) GroupLayers(false);
        ImGui.SameLine();
        if (ImGui.SmallButton(L.T("复制","Duplicate"))) Duplicate(false);
        ImGui.SameLine();
        if (ImGui.SmallButton(L.T("左右对称复制","Mirror copy X"))) Duplicate(true);
        if (ImGui.SmallButton(L.T("水平翻转","Flip X")))
        {
            foreach (var l in Selection) l.Spatial = l.Spatial with { FlipX = !l.Spatial.FlipX };
            Changed();
        }
        ImGui.SameLine();
        if (ImGui.SmallButton(L.T("垂直翻转","Flip Y")))
        {
            foreach (var l in Selection) l.Spatial = l.Spatial with { FlipY = !l.Spatial.FlipY };
            Changed();
        }
        ImGui.Checkbox(L.T("网格 0.1 米","Grid 0.1 m"), ref gridSnap);
        ImGui.SameLine();
        ImGui.Checkbox(L.T("地面","Ground"), ref floorSnap);
        ImGui.SameLine();
        ImGui.Checkbox(L.T("图片边缘","Image edges"), ref edgeSnap);
    }

    static Vector3 BoundsOf(Layer l)
    {
        var m = l.Spatial.Rotation;
        var size = l.Box.Size / 2;
        return Vector3.Abs(Vector3.TransformNormal(Vector3.UnitX,m)) * size.X +
            Vector3.Abs(Vector3.TransformNormal(Vector3.UnitY,m)) * size.Y;
    }

    Vector3 Align(Layer l, Vector3 pos, Vector3 axis)
    {
        var span = BoundsOf(l);
        for (int i=0; i<3; i++)
        {
            if (axis != Vector3.Zero && Math.Abs(axis[i]) < .999f) continue;
            float best = .065f, delta = 0;
            void Try(float gap) { if (Math.Abs(gap)<best) { best=Math.Abs(gap); delta=gap; } }
            if (gridSnap) Try(MathF.Round(pos[i]*10)/10-pos[i]);
            if (floorSnap && i==1) Try(span.Y-pos.Y);
            if (edgeSnap)
                foreach (var other in layers)
                {
                    if (other==l || group.Contains(other) || !other.Spatial.Fixed) continue;
                    var ext = BoundsOf(other);
                    for (int a=-1;a<=1;a+=2)
                        for (int b=-1;b<=1;b+=2) Try(other.Center[i]+ext[i]*a-pos[i]-span[i]*b);
                }
            pos[i] += delta;
        }
        return pos;
    }

    void BoxSelect(Vector2 mouse, Func<int,Vector2,Vector2,bool> inside)
    {
        if (boxStart is not {} from) return;
        var a=Vector2.Min(from,mouse);
        var b=Vector2.Max(from,mouse);
        var draw=ImGui.GetWindowDrawList();
        draw.AddRectFilled(a,b,0x304FC3FF);
        draw.AddRect(a,b,Highlight);
        if (ImGui.IsMouseDown(ImGuiMouseButton.Left)) return;
        boxStart=null;
        var hits=layers.Where((l,i)=>inside(i,a,b)).ToList();
        if (boxMode) boxMode = false;
        if (hits.Count==0) return;
        if (!extendBox) group.Clear(); else if (Chosen is {} active) group.Add(active);
        group.UnionWith(hits);
        selected=anchorIndex=layers.IndexOf(hits[^1]);
        ExpandGroups();
    }
}
