using System.Numerics;
namespace PowderGif;

/// 旧画面默认沿用镜头平面。关闭后，相对于载体原点放置，Y 向上，Z 向前。
public sealed record Placement
{
    public int Group { get; init; }
    public bool FlipX { get; init; }
    public bool FlipY { get; init; }
    public Effects Fx { get; init; } = new();
    public bool Fixed { get; init; }
    public float Z { get; init; }
    public float RX { get; init; }
    public float RY { get; init; }
    public float RZ { get; init; }
    public float Width { get; init; } = 1;
    public float Height { get; init; } = 1;
    public bool DoubleSided { get; init; } = true;

    internal static readonly Placement Default = new();
    internal const float Rad = MathF.PI / 180;
    internal Vector2 Stretch => new(Width, Height);
    internal Vector3 Angles => new(RX, RY, RZ);
    internal Matrix4x4 Rotation => !Fixed ? Matrix4x4.Identity :
        Matrix4x4.CreateRotationX(RX * Rad) * Matrix4x4.CreateRotationY(RY * Rad) * Matrix4x4.CreateRotationZ(RZ * Rad);

    internal Placement WithAngles(Vector3 angles) => this with { RX = angles.X, RY = angles.Y, RZ = angles.Z };

    // Rotate about a carrier axis. Recover XYZ Euler angles even at a +/-90 degree pitch.
    internal Placement Turn(Vector3 axis, float radians)
    {
        return FromRotation(Rotation * Matrix4x4.CreateFromAxisAngle(axis, radians));
    }

    internal Placement FromRotation(Matrix4x4 m)
    {
        float c = MathF.Sqrt(m.M11 * m.M11 + m.M12 * m.M12);
        float y = MathF.Atan2(-m.M13, c);
        float x = c > 1e-5f ? MathF.Atan2(m.M23, m.M33) : MathF.Atan2(-m.M32, m.M22);
        float z = c > 1e-5f ? MathF.Atan2(m.M12, m.M11) : 0;
        return WithAngles(new Vector3(x, y, z) / Rad);
    }

    internal void Validate()
    {
        if (Fx == null || !Fx.Valid || Group < 0) throw new InvalidDataException(L.T("无效特效参数", "Invalid effect settings"));
        if (!(Width is >= .1f and <= 5 && Height is >= .1f and <= 5 &&
              Z is >= -6 and <= 6 && float.IsFinite(RX) && float.IsFinite(RY) && float.IsFinite(RZ)))
            throw new InvalidDataException(L.T("空间参数无效，请重置摆放。", "Invalid 3D values. Reset the placement."));
    }
}

// Both preview and export use the same camera-facing anchor. A fixed layer never moves it.
static class Billboard
{
    internal static double Anchor(IEnumerable<double> heights)
    {
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        foreach (var h in heights) { low = Math.Min(low, h); high = Math.Max(high, h); }
        return low > high ? 0 : (low + high) / 2;
    }
}

/// 相机独立于保存的摆放参数。所有屏幕坐标都使用 ImGui 窗口坐标。
readonly struct View3D
{
    public const float Near = .04f;
    public readonly Vector3 Eye, Back, Right, Up;
    public readonly Vector2 Middle;
    public readonly float Focal, Ortho;
    public float ScaleDepth(float depth) => Ortho > 0 ? Ortho : depth;

    public View3D(Vector2 origin, Vector2 area, Vector3 focus, float yaw, float pitch, float distance, bool orthographic = false)
    {
        Middle = origin + area * .5f;
        Focal = area.Y * 1.15f;
        Back = new(MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), MathF.Cos(yaw) * MathF.Cos(pitch));
        Right = new(MathF.Cos(yaw), 0, -MathF.Sin(yaw));
        Up = Vector3.Cross(Back, Right);
        Ortho = orthographic ? distance : 0;
        Eye = focus + (orthographic ? 80 : distance) * Back;
    }

    public float Depth(Vector3 point) => Vector3.Dot(Eye - point, Back);
    public Vector2 Project(Vector3 point)
    {
        var d = point - Eye;
        return Middle + new Vector2(Vector3.Dot(d, Right), -Vector3.Dot(d, Up)) * (Focal / MathF.Max(ScaleDepth(Depth(point)), Near));
    }

    public Vector3 Ray(Vector2 mouse)
    {
        if (Ortho > 0) return -Back;
        var offset = (mouse - Middle) / Focal;
        return Right * offset.X - Up * offset.Y - Back;
    }

    public bool Intersect(Vector2 mouse, Vector3 center, Vector3 normal, out Vector3 hit)
    {
        var origin = Ortho > 0 ? Eye - Pan(mouse - Middle, Ortho) : Eye;
        var ray = Ray(mouse);
        float facing = Vector3.Dot(ray, normal);
        float t = Math.Abs(facing) < 1e-5f ? -1 : Vector3.Dot(center - origin, normal) / facing;
        hit = origin + t * ray;
        return t >= Near;
    }

    public Vector3 Pan(Vector2 pixels, float depth) => (Up * pixels.Y - Right * pixels.X) * (ScaleDepth(depth) / Focal);

    // A plane that contains the axis and faces the drag's initial viewpoint.
    public bool Along(Vector2 mouse, Vector3 center, Vector3 axis, out float offset)
    {
        var toEye = Ortho > 0 ? Back : Vector3.Normalize(Eye - center);
        var normal = toEye - axis * Vector3.Dot(axis, toEye);
        offset = 0;
        if (normal.LengthSquared() < .001f || !Intersect(mouse, center, normal, out var hit)) return false;
        offset = Vector3.Dot(hit - center, axis);
        return true;
    }

    public bool Angle(Vector2 from, Vector2 to, Vector3 center, Vector3 axis, out float angle)
    {
        angle = 0;
        if (!Intersect(from, center, axis, out var a) || !Intersect(to, center, axis, out var b)) return false;
        a -= center;
        b -= center;
        if (a.LengthSquared() < 1e-7f || b.LengthSquared() < 1e-7f) return false;
        angle = MathF.Atan2(Vector3.Dot(axis, Vector3.Cross(a, b)), Vector3.Dot(a, b));
        return true;
    }

    public static float SegmentDistance(Vector2 point, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float u = Math.Clamp(Vector2.Dot(point - a, ab) / MathF.Max(1e-6f, ab.LengthSquared()), 0, 1);
        return Vector2.Distance(point, a + u * ab);
    }
}

// Half vectors point right and up. UV (0,0) is the top-left corner of the *visible* image.
readonly record struct Surface(Vector3 Center, Vector3 Right, Vector3 Up, bool DoubleSided)
{
    public Vector3 Normal => Vector3.Normalize(Vector3.Cross(Right, Up));
    public Vector3 At(float u, float v) => Center + (2 * u - 1) * Right + (1 - 2 * v) * Up;
    public float Bottom => Center.Y - Math.Abs(Right.Y) - Math.Abs(Up.Y);
    public bool Visible(View3D view) => DoubleSided || Vector3.Dot(Normal, view.Ortho > 0 ? view.Back : view.Eye - Center) > 0;

    public static Surface Create(View3D view, Vector3 position, Vector2 size, Placement pose, float anchor)
    {
        if (pose.Fixed)
        {
            var r = pose.Rotation;
            return new(position, Vector3.TransformNormal(Vector3.UnitX, r) * (size.X * .5f),
                Vector3.TransformNormal(Vector3.UnitY, r) * (size.Y * .5f), pose.DoubleSided);
        }

        var pivot = new Vector3(0, anchor, 0);
        var look = view.Ortho > 0 ? view.Back : view.Eye - pivot;
        var right = Vector3.Cross(view.Up, look);
        right = right.LengthSquared() > 1e-7f ? Vector3.Normalize(right) : view.Right;
        var up = Vector3.Cross(look, right);
        up = up.LengthSquared() > 1e-7f ? Vector3.Normalize(up) : view.Up;
        return new(pivot + position.X * right + (position.Y - anchor) * up,
            right * (size.X * .5f), up * (size.Y * .5f), true);
    }

    public bool InsideBox(View3D view, Vector2 min, Vector2 max)
    {
        if (!Visible(view)) return false;
        for (int i=0; i<4; i++)
        {
            var corner=At(i%2,i/2);
            var p=view.Project(corner);
            if (view.Depth(corner)<View3D.Near || p.X<min.X || p.X>max.X || p.Y<min.Y || p.Y>max.Y) return false;
        }
        return true;
    }

    public float Pick(View3D view, Vector2 mouse)
    {
        if (!Visible(view) || !view.Intersect(mouse, Center, Normal, out var hit)) return float.PositiveInfinity;
        var d = hit - Center;
        return Math.Abs(Vector3.Dot(d, Right)) <= Right.LengthSquared() &&
            Math.Abs(Vector3.Dot(d, Up)) <= Up.LengthSquared() ? view.Depth(hit) : float.PositiveInfinity;
    }
}

// Rotate and scale around the active image without rotating camera-facing layers.
readonly record struct TransformState(Vector3 Center, float Size, Placement Pose)
{
    public TransformState Follow(TransformState start, TransformState end)
    {
        var ratio = end.Size / start.Size;
        var stretch = Pose.Stretch * (end.Pose.Stretch / start.Pose.Stretch);
        var offset = (Center - start.Center) * ratio;
        var pose = Pose;
        bool local = Pose.Fixed && start.Pose.Fixed && end.Pose.Fixed;
        bool has3d = (Pose.Fixed || Pose.Fx.Emitting) && (start.Pose.Fixed || start.Pose.Fx.Emitting) && (end.Pose.Fixed || end.Pose.Fx.Emitting);
        if (local && start.Pose.Angles != end.Pose.Angles)
        {
            var turn = Matrix4x4.Transpose(start.Pose.Rotation) * end.Pose.Rotation;
            offset = Vector3.TransformNormal(offset, turn);
            pose = pose.FromRotation(Pose.Rotation * turn);
        }
        var next = end.Center + offset;
        if (!has3d) next.Z = Center.Z;
        return new(next, Math.Clamp(Size * ratio, .1f, 3), pose with
        {
            Width = Math.Clamp(stretch.X, .1f, 5),
            Height = Math.Clamp(stretch.Y, .1f, 5),
            Z = next.Z
        });
    }
}
