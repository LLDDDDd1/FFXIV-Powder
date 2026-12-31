using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace PowderGif;

sealed partial class MainWindow
{
    enum Tool { Move, Rotate, Scale }
    sealed record Gesture(Layer Layer, int Axis, Tool Tool, Vector2 From, Vector3 Center, float Size, Placement Pose, Vector3 Pivot, Vector3 Direction, Dictionary<Layer, TransformState> Initial);
    Tool selectedTool;
    Gesture? gesture;
    Vector3 focus = new(0, 1, 0);
    float yaw = .48f, pitch = .28f, distance = 4, spatialFooter = 205;
    bool frameScene = true, reference = true;
    const int FreeMove = 3, NoHandle = -1;
    static readonly Vector3[] Axes = [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ];
    static readonly uint[] AxisColors = [0xFF7874FF, 0xFF84DA68, 0xFFFFAC62];
    const uint Highlight = 0xFF58D6FF;

    void DrawFacing(Layer layer)
    {
        bool billboard = !layer.Spatial.Fixed;
        if (ImGui.Checkbox(L.T("始终面向镜头", "Always face camera"), ref billboard))
        {
            foreach (var l in Selection) l.Spatial = l.Spatial with { Fixed = !billboard, Fx = billboard ? l.Spatial.Fx with { Orbit = 0 } : l.Spatial.Fx };
            gesture = null;
            frameScene = true;
            Changed();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(L.T("关闭后可在 3D 摆放页移动和旋转图片。图片会跟随载体移动、转身。",
                "Turn off to position and rotate in 3D. The image moves and turns with the target."));
        if (billboard) return;
        ImGui.SameLine();
        bool both = layer.Spatial.DoubleSided;
        if (ImGui.Checkbox(L.T("双面显示", "Both sides"), ref both))
        {
            foreach (var l in Selection) l.Spatial = l.Spatial with { DoubleSided = both };
            Changed();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("背面看到的是镜像。", "The back shows a mirrored image."));
    }

    void DrawSpatial()
    {
        float ui = ImGuiHelpers.GlobalScale;
        DrawSource(true);
        if (layers.Count == 0)
        {
            ImGui.TextWrapped(L.T("在这里添加或粘贴图片，默认跟随载体转动。", "Add or paste images here to rotate with the target by default."));
            return;
        }
        DrawLayers();
        if (Chosen is not { } layer) return;
        DrawFacing(layer);
        ImGui.SameLine();
        if (ImGui.SmallButton(L.T("重置摆放", "Reset pose")))
        {
            foreach (var l in Selection)
            {
                l.Spatial = new() { Fixed = l.Spatial.Fixed, Group = l.Spatial.Group, Fx = l.Spatial.Fx };
                (l.X, l.Height, l.Size) = (0, .94f, 1);
            }
            frameScene = true;
            Changed();
        }
        SpatialTools();
        DrawViewButtons(layer);
        var tall = Math.Max(180 * ui, Room() - spatialFooter);
        DrawSpatialCanvas(tall);
        float start = ImGui.GetCursorPosY();
        if (Chosen is not { } chosen) return;
        var pose = chosen.Spatial;
        var before = (chosen.Center, chosen.Size, chosen.Spatial);
        var pivot = Pivot(chosen);
        ImGui.TextWrapped(L.T("W/E/R 移动旋转缩放 · 右键环绕 · 中键平移 · Shift 吸附",
            "W/E/R tools · Right orbit · Middle pan · Shift snap"));
        ImGui.TextWrapped(pose.Fx.Emitting
            ? L.T("发射起点相对载体摆放。X 左右，Y 高度，Z 前后。", "Spawn origin relative to target. X across, Y height, Z depth.")
            : pose.Fixed
            ? L.T("相对载体摆放。X 左右，Y 高度，Z 前后。", "Relative to target. X across, Y height, Z depth.")
            : L.T("当前朝向镜头。取消勾选即可用三维坐标轴。", "Camera-facing. Uncheck above to use the 3D axes."));
        using var width = ImRaii.ItemWidth(-103 * ui);
        const ImGuiSliderFlags clamp = ImGuiSliderFlags.AlwaysClamp;
        bool edited = false;
        if (pose.Fixed || pose.Fx.Emitting)
        {
            var pos = chosen.Center;
            if (ImGui.DragFloat3(pose.Fx.Emitting ? L.T("发射起点 XYZ", "Spawn origin XYZ") : L.T("位置 XYZ", "XYZ position"), ref pos, .01f, -Far, Far, "%.2f m", clamp))
            {
                Move(chosen, pos);
                pose = chosen.Spatial;
                edited = true;
            }
            if (pose.Fixed)
            {
                var angles = pose.Angles;
                if (ImGui.DragFloat3(L.T("旋转 XYZ", "XYZ rotation"), ref angles, .5f, -180, 180, "%.1f°", clamp))
                {
                    pose = pose.WithAngles(angles);
                    edited = true;
                }
            }
        }
        else
        {
            var xy = new Vector2(chosen.X, chosen.Height);
            if (ImGui.DragFloat2(L.T("位置 XY", "XY position"), ref xy, .01f, -Far, Far, "%.2f m", clamp))
            {
                Move(chosen, new(xy, pose.Z));
                edited = true;
            }
        }
        var stretch = pose.Stretch;
        edited |= ImGui.DragFloat(L.T("整体缩放", "Scale"), ref chosen.Size, .01f, .1f, 3, "%.2f ×", clamp);
        if (ImGui.DragFloat2(L.T("宽 / 高", "Width / height"), ref stretch, .01f, .1f, 5, "%.2f ×", clamp))
        {
            pose = pose with { Width = stretch.X, Height = stretch.Y };
            edited = true;
        }
        if (edited)
        {
            chosen.Spatial = pose;
            if (pose.Fixed && (before.Spatial.Angles != pose.Angles || before.Size != chosen.Size))
            {
                var delta = Matrix4x4.Transpose(before.Spatial.Rotation) * pose.Rotation;
                Move(chosen, pivot + Vector3.TransformNormal(before.Center - pivot, delta) * (chosen.Size / before.Size));
            }
            TransformOthers(chosen, before.Center, before.Size, before.Spatial);
            Changed();
        }
        var size = chosen.Box.Size;
        ImGui.Checkbox(L.T("人物参照", "Reference"), ref reference);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("仅用于比较大小。宠物的实际比例和挂点以游戏为准。",
            "Scale reference only. Minion scale and attachment points may vary in game."));
        ImGui.SameLine();
        ImGui.TextDisabled(L.T($"图 {selected + 1}   {size.X:0.00} × {size.Y:0.00} 米", $"#{selected + 1}   {size.X:0.00} × {size.Y:0.00} m"));
        spatialFooter = ImGui.GetCursorPosY() - start + ImGui.GetStyle().ItemSpacing.Y;
    }

    void DrawViewButtons(Layer layer)
    {
        bool canMove = layer.Spatial.Fixed || layer.Spatial.Fx.Emitting;
        void Mode(Tool tool, string name, bool enabled)
        {
            using var off = ImRaii.Disabled(!enabled);
            using var tint = ImRaii.PushColor(ImGuiCol.Button, ImGui.GetColorU32(ImGuiCol.ButtonActive), enabled && selectedTool == tool);
            if (ImGui.Button(name)) selectedTool = tool;
            ImGui.SameLine();
        }
        Mode(Tool.Move, L.T("移动", "Move"), canMove);
        Mode(Tool.Rotate, L.T("旋转", "Rotate"), layer.Spatial.Fixed);
        Mode(Tool.Scale, L.T("缩放", "Scale"), canMove);
        if (ImGui.Button(L.T("正面", "Front"))) (yaw, pitch) = (0, 0);
        ImGui.SameLine();
        if (ImGui.Button(L.T("侧面", "Side"))) (yaw, pitch) = (MathF.PI / 2, 0);
        ImGui.SameLine();
        if (ImGui.Button(L.T("俯视", "Top"))) (yaw, pitch) = (0, MathF.PI / 2);
        ImGui.SameLine();
        if (ImGui.Button(L.T("全景", "Fit"))) { (yaw, pitch, frameScene) = (.48f, .28f, true); }
    }

    static void Move(Layer layer, Vector3 pos)
    {
        layer.X = Math.Clamp(pos.X, -Far, Far);
        layer.Height = Math.Clamp(pos.Y, Low, High);
        layer.Spatial = layer.Spatial with { Z = Math.Clamp(pos.Z, -Far, Far) };
    }

    void Drag3D(View3D view, Vector2 mouse, Gesture g)
    {
        float Snap(float v, float step) => ImGui.GetIO().KeyShift ? MathF.Round(v / step) * step : v;
        if (g.Tool == Tool.Scale)
        {
            var c = view.Project(g.Pivot);
            float ratio = Vector2.Distance(mouse, c) / Math.Max(1, Vector2.Distance(g.From, c));
            g.Layer.Size = Math.Clamp(Snap(g.Size * ratio, .1f), .1f, 3);
            Move(g.Layer, g.Pivot + (g.Center-g.Pivot)*(g.Layer.Size/g.Size));
        }
        else if (g.Tool == Tool.Rotate)
        {
            var axis = g.Direction;
            if (view.Angle(g.From, mouse, g.Pivot, axis, out var angle))
            {
                angle = Snap(angle, MathF.PI / 12);
                g.Layer.Spatial = g.Pose.Turn(axis, angle);
                Move(g.Layer, g.Pivot + Vector3.TransformNormal(g.Center-g.Pivot, Matrix4x4.CreateFromAxisAngle(axis,angle)));
            }
        }
        else if (g.Axis == FreeMove)
        {
            var pos = g.Center + view.Pan(g.From - mouse, view.Depth(g.Center));
            Move(g.Layer, Align(g.Layer,new(Snap(pos.X, .1f), Snap(pos.Y, .1f), Snap(pos.Z, .1f)),Vector3.Zero));
        }
        else
        {
            var axis = g.Direction;
            if (view.Along(g.From, g.Center, axis, out var start) && view.Along(mouse, g.Center, axis, out var current))
                Move(g.Layer, Align(g.Layer,g.Center + axis * Snap(current - start, .1f),axis));
        }
        TransformOthers(g.Layer, g.Center, g.Size, g.Pose, g.Initial);
        Changed();
    }

    void FrameAll(Vector2 area)
    {
        var min = Vector3.Zero;
        var max = new Vector3(0, 2, 0);
        foreach (var l in layers)
        {
            var fx = l.Spatial.Fx;
            var p = new Vector3(l.X, l.Height, l.Spatial.Fixed || fx.Emitting ? l.Spatial.Z : 0);
            float radius = Math.Max(l.Box.Size.Length() * .5f, fx.Emitting ? fx.EmitSpread : 0);
            min = Vector3.Min(min, p - new Vector3(radius));
            max = Vector3.Max(max, p + new Vector3(radius));
            if (fx.Emitting)
            {
                var end = p + Vector3.UnitY * (fx.EmitDirection * fx.EmitDistance);
                min = Vector3.Min(min, end - new Vector3(radius));
                max = Vector3.Max(max, end + new Vector3(radius));
            }
        }
        focus = (min + max) / 2;
        var span = max - min;
        distance = Math.Clamp(Math.Max(span.Y, span.X * area.Y / area.X) * 1.55f + span.Z * .25f, 2, 120);
        frameScene = false;
    }
}
