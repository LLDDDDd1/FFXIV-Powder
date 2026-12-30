using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace PowderGif;

sealed partial class MainWindow
{
    readonly record struct SpriteFrame(ImTextureID Handle, Vector2 Min, Vector2 Max, uint Tint);
    readonly record struct Tile(float Depth, int Index, Vector2 Min, Vector2 Max);
    readonly List<Tile> tiles = new(640);
    readonly Surface[] planes = new Surface[Package.MaxPieces];
    readonly SpriteFrame[] sprites = new SpriteFrame[Package.MaxPieces];

    SpriteFrame? CurrentFrame(Layer l)
    {
        if (l.Sheet is not { } s || l.Plan is not { } p || l.Textures.Length != s.Parts) return null;
        var fx = l.Spatial.Fx;
        var elapsed = clock.Elapsed.TotalSeconds * 30 - fx.Start;
        if (elapsed < 0) return null;
        int time = (int)(elapsed % p.End);
        int frame = p.Keys.Last(k => k.Time <= time).Frame;
        var r = s.Rect(frame);
        uint tint = ImGui.ColorConvertFloat4ToU32(new(new Vector3(Math.Min(1, fx.Glow * l.Brightness / l.Baked)), fx.Alpha));
        var middle = new Vector2(r.X + r.Width / 2f, r.Y + r.Height / 2f);
        var half = new Vector2(s.Width, s.Height) * (s.Inner / 2f / Math.Max(s.Width, s.Height));
        if (l.Spatial.FlipX) half.X *= -1;
        if (l.Spatial.FlipY) half.Y *= -1;
        return new(l.Textures[frame / s.PerPart].Handle, (middle - half) / s.Side, (middle + half) / s.Side, tint);
    }

    void DrawSpatialCanvas(float height)
    {
        float ui = ImGuiHelpers.GlobalScale;
        var area = new Vector2(Math.Max(1, ImGui.GetContentRegionAvail().X), height);
        var corner = ImGui.GetCursorScreenPos();
        var mouse = ImGui.GetMousePos();
        var io = ImGui.GetIO();
        if (frameScene) FrameAll(area);
        ImGui.InvisibleButton("space", area, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonMiddle | ImGuiButtonFlags.MouseButtonRight);
        bool hover = ImGui.IsItemHovered(), active = ImGui.IsItemActive();
        if (!active || !ImGui.IsMouseDown(ImGuiMouseButton.Left)) gesture = null;
        if (hover && gesture == null)
        {
            ImGuiP.SetItemUsingMouseWheel();
            distance = Math.Clamp(distance * MathF.Pow(.86f, io.MouseWheel), .2f, 120);
        }
        if (active && gesture == null && ImGui.IsMouseDragging(ImGuiMouseButton.Right))
        {
            yaw -= io.MouseDelta.X * .009f;
            pitch = Math.Clamp(pitch + io.MouseDelta.Y * .009f, -MathF.PI / 2, MathF.PI / 2);
        }
        View3D Camera() => new(corner, area, focus, yaw, pitch, distance, orthographic);
        if (active && gesture == null && ImGui.IsMouseDragging(ImGuiMouseButton.Middle))
            focus += Camera().Pan(io.MouseDelta, distance);
        var view = Camera();
        if (gesture is { } held && layers.Contains(held.Layer) && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            Drag3D(view, mouse, held);

        float anchor = (float)Billboard.Anchor(layers.Where(l => !l.Spatial.Fixed).Select(l => (double)l.Height));
        int picked = -1;
        float nearest = float.PositiveInfinity;
        for (int i = 0; i < layers.Count; i++)
        {
            var l = layers[i];
            planes[i] = AnimatedPlane(view, l, anchor);
            float depth = planes[i].Pick(view, mouse);
            if (float.IsFinite(depth) && depth <= nearest) { picked = i; nearest = depth; }
        }

        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(corner, corner + area, true);
        try
        {
            draw.AddRectFilled(corner, corner + area, 0xFF26211E, 6);
            Ground(view, ui);
            if (reference)
            {
                var figure = Figure.All[Math.Clamp(config.Figure, 0, Figure.All.Length - 1)];
                var wrap = Plugin.Textures.GetFromManifestResource(typeof(MainWindow).Assembly, $"PowderGif.{figure.File}.png").GetWrapOrEmpty();
                var person = new Surface(new(0, Figure.Canvas.Y / 2, 0), new(Figure.Canvas.X / 2, 0, 0), new(0, Figure.Canvas.Y / 2, 0), true);
                Patch(view, person, new(wrap.Handle, Vector2.Zero, Vector2.One, 0x659FADB8), Vector2.Zero, Vector2.One);
            }

            // Subdivide only in directions with a depth gradient. Small tiles keep perspective accurate
            // with ImGui's affine UV interpolation and allow overlapping layers to cross in depth.
            tiles.Clear();
            for (int i = 0; i < layers.Count; i++)
            {
                var p = planes[i];
                if (!p.Visible(view) || CurrentFrame(layers[i]) is not { } frame) continue;
                sprites[i] = frame;
                int Steps(Vector3 half) => Math.Clamp(1 + (int)(Math.Abs(Vector3.Dot(half, view.Back)) * 48 /
                    Math.Max(.1f, view.Depth(p.Center))), 1, 12);
                int nx = Steps(p.Right), ny = Steps(p.Up);
                for (int y = 0; y < ny; y++)
                    for (int x = 0; x < nx; x++)
                    {
                        Vector2 lo = new((float)x / nx, (float)y / ny), hi = new((float)(x + 1) / nx, (float)(y + 1) / ny);
                        var mid = (lo + hi) / 2;
                        tiles.Add(new(view.Depth(p.At(mid.X, mid.Y)), i, lo, hi));
                    }
            }
            tiles.Sort(static (a, b) => a.Depth == b.Depth ? a.Index.CompareTo(b.Index) : b.Depth.CompareTo(a.Depth));
            foreach (var t in tiles) Patch(view, planes[t.Index], sprites[t.Index], t.Min, t.Max);
            for (int i = 0; i < layers.Count; i++)
            {
                var p = planes[i];
                if (i != selected && !p.Visible(view)) continue;
                uint color = i == selected ? Highlight : Marked(i) ? 0xFFFFC278 : i == picked && hover ? 0xCEFFFFFF : 0x55FFFFFF;
                var a = p.At(0, 0); var b = p.At(1, 0); var c = p.At(1, 1); var d = p.At(0, 1);
                Line(view, a, b, color, ui); Line(view, b, c, color, ui);
                Line(view, c, d, color, ui); Line(view, d, a, color, ui);
                if (view.Depth(a) > View3D.Near && layers.Count > 1) draw.AddText(view.Project(a) + new Vector2(4, 2) * ui, color, $"{i + 1}");
            }

            int handle = NoHandle;
            if (Chosen is { Spatial.Fixed: true } current)
            {
                var feet = current.Center with { Y = 0 };
                Line(view, feet, current.Center, 0x80989288, ui);
                if (view.Depth(feet) >= View3D.Near) draw.AddCircleFilled(view.Project(feet), 3 * ui, 0xAFBCB3A8);
                if (!boxMode) handle = Handles(view, selectedTool == Tool.Move ? current.Center : Pivot(current), mouse, ui, hover, area.Y);
            }
            if (hover && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && (boxMode || picked < 0 && handle == NoHandle))
            {
                boxStart = mouse;
                extendBox = io.KeyCtrl || io.KeyShift;
            }
            else if (hover && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                if (handle == NoHandle && picked >= 0 && !PickLayer(picked, true)) picked = -1;
                if ((handle != NoHandle || picked >= 0) && Chosen is { Spatial.Fixed: true } l)
                {
                    bool free = handle < 0 || handle == FreeMove;
                    gesture = new(l, free ? FreeMove : handle, free ? Tool.Move : selectedTool, mouse, l.Center, l.Size, l.Spatial, Pivot(l), free ? Vector3.Zero : Axis(handle), group.ToDictionary(item => item, State));
                }
            }
            if (boxStart != null) BoxSelect(mouse, (i,a,b) => planes[i].InsideBox(view,a,b));
            if (gesture != null || (hover && (picked >= 0 || handle != NoHandle))) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (Chosen != null)
            {
                var p = planes[selected];
                var where = corner + new Vector2(9, 7) * ui;
                string note = view.Depth(p.Center) <= View3D.Near ? L.T("点击「全景」找回图片", "Click Fit to locate the image")
                    : !p.Visible(view) ? L.T("背面隐藏", "Hidden back face")
                    : p.Bottom < -.01f && Chosen.Spatial.Fixed ? L.T("画面部分位于地面以下", "Partly below ground") : "";
                if (note.Length > 0) draw.AddText(where, Highlight, note);
            }
        }
        finally { draw.PopClipRect(); }
    }

    static void Ground(View3D view, float ui)
    {
        for (int i = -14; i <= 14; i++)
        {
            float x = i * .5f;
            uint color = i % 2 == 0 ? 0x35CCBCACu : 0x18CCBCACu;
            Line(view, new(-7, 0, x), new(7, 0, x), i == 0 ? 0x927874FF : color, ui);
            Line(view, new(x, 0, -7), new(x, 0, 7), i == 0 ? 0x92FFAC62 : color, ui);
        }
        Line(view, Vector3.Zero, Vector3.UnitY * 2, 0x6584DA68, ui);
        if (view.Depth(Vector3.Zero) > View3D.Near)
        {
            var p = view.Project(Vector3.Zero);
            var draw = ImGui.GetWindowDrawList();
            draw.AddCircle(p, 5 * ui, 0xBAB7AEA4, 16, 1.5f * ui);
            draw.AddText(p + new Vector2(7, 7) * ui, 0xBAB7AEA4, L.T("载体原点", "Origin"));
        }
    }

    static void Line(View3D view, Vector3 a, Vector3 b, uint color, float stroke)
    {
        float d1 = view.Depth(a), d2 = view.Depth(b);
        if (d1 < View3D.Near && d2 < View3D.Near) return;
        if (d1 < View3D.Near) a = Vector3.Lerp(a, b, (View3D.Near - d1) / (d2 - d1));
        else if (d2 < View3D.Near) b = Vector3.Lerp(b, a, (View3D.Near - d2) / (d1 - d2));
        ImGui.GetWindowDrawList().AddLine(view.Project(a), view.Project(b), color, stroke);
    }

    // Clip a tile at the camera rather than dropping the entire image as an edge passes the eye.
    static void Patch(View3D view, Surface plane, SpriteFrame frame, Vector2 lo, Vector2 hi)
    {
        Span<Vector2> corners = stackalloc Vector2[] { lo, new(hi.X, lo.Y), hi, new(lo.X, hi.Y) };
        Span<Vector2> xy = stackalloc Vector2[5];
        Span<Vector2> uv = stackalloc Vector2[5];
        var prev = corners[3];
        float before = view.Depth(plane.At(prev.X, prev.Y));
        int count = 0;
        foreach (var v in corners)
        {
            var world = plane.At(v.X, v.Y);
            float now = view.Depth(world);
            if ((before < View3D.Near) != (now < View3D.Near))
            {
                var edge = Vector2.Lerp(prev, v, (View3D.Near - before) / (now - before));
                xy[count] = view.Project(plane.At(edge.X, edge.Y));
                uv[count++] = frame.Min + edge * (frame.Max - frame.Min);
            }
            if (now >= View3D.Near)
            {
                xy[count] = view.Project(world);
                uv[count++] = frame.Min + v * (frame.Max - frame.Min);
            }
            before = now;
            prev = v;
        }
        var draw = ImGui.GetWindowDrawList();
        for (int i = 1; i + 1 < count; i += 2)
        {
            int last = Math.Min(i + 2, count - 1);
            draw.AddImageQuad(frame.Handle, xy[0], xy[i], xy[i + 1], xy[last], uv[0], uv[i], uv[i + 1], uv[last], frame.Tint);
        }
    }

    int Handles(View3D view, Vector3 center, Vector2 mouse, float ui, bool hovered, float height)
    {
        var draw = ImGui.GetWindowDrawList();
        float depth = view.Depth(center);
        if (depth <= View3D.Near) return NoHandle;
        var c = view.Project(center);
        float radius = Math.Min(65 * ui, .28f * height), length = radius * view.ScaleDepth(depth) / view.Focal;
        int hot = NoHandle;
        float best = 8 * ui;
        void Test(int axis, float distance)
        {
            if (!hovered || distance >= best) return;
            best = distance;
            hot = axis;
        }
        uint Color(int i, uint normal) => (gesture?.Axis ?? hot) == i ? Highlight : normal;
        if (selectedTool == Tool.Rotate)
        {
            const int segments = 64;
            for (int k = 0; k < 3; k++)
            {
                var toEye = view.Ortho > 0 ? view.Back : Vector3.Normalize(view.Eye - center);
                if (Math.Abs(Vector3.Dot(toEye, Axis(k))) < .05f) continue;
                Vector2 At(int i)
                {
                    float t = MathF.Tau * i / segments;
                    return view.Project(center + length * (MathF.Cos(t) * Axis((k + 1) % 3) + MathF.Sin(t) * Axis((k + 2) % 3)));
                }
                var prev = At(0);
                for (int i = 1; i <= segments; i++)
                {
                    var point = At(i);
                    Test(k, View3D.SegmentDistance(mouse, prev, point));
                    draw.AddLine(prev, point, Color(k, AxisColors[k]), 2.6f * ui);
                    prev = point;
                }
            }
        }
        else if (selectedTool == Tool.Scale)
        {
            Test(0, Math.Abs(Vector2.Distance(mouse, c) - radius));
            draw.AddCircle(c, radius, Color(0, 0xFFEABBF7), 64, 2.6f * ui);
            for (int i = 0; i < 4; i++)
            {
                var point = c + new Vector2(MathF.Cos(i * MathF.PI / 2), MathF.Sin(i * MathF.PI / 2)) * radius;
                draw.AddRectFilled(point - new Vector2(4 * ui), point + new Vector2(4 * ui), Color(0, 0xFFEABBF7), 1);
            }
        }
        else
        {
            for (int i = 0; i < 3; i++)
            {
                var tip = view.Project(center + length * Axis(i));
                if (Vector2.Distance(c, tip) < 13 * ui) continue;
                var direction = Vector2.Normalize(tip - c);
                var edge = new Vector2(direction.Y, -direction.X) * 4.5f * ui;
                var end = tip - direction * 10 * ui;
                Test(i, View3D.SegmentDistance(mouse, c + direction * 9 * ui, tip));
                uint color = Color(i, AxisColors[i]);
                draw.AddLine(c, end, color, 3 * ui);
                draw.AddTriangleFilled(tip, end + edge, end - edge, color);
                draw.AddText(tip + direction * 11 * ui - new Vector2(4, 8) * ui, color, "XYZ"[i].ToString());
            }
        }
        if (hovered && Vector2.Distance(c, mouse) <= 8 * ui) hot = FreeMove;
        draw.AddCircleFilled(c, 6 * ui, 0xFF332923);
        draw.AddCircle(c, 6 * ui, Color(FreeMove, 0xFFEAEAEA), 16, 2 * ui);
        return hot;
    }
}
