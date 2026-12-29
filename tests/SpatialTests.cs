using System.Numerics;
using System.Text.Json;
using PowderGif;

static class SpatialTests
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    public static void Run(string root, string gif, string still, string? tone)
    {
        Directory.CreateDirectory(root);
        var s = new Placement { Fixed = true, RX = 18, RY = -42, RZ = 13, Z = .6f, Width = 1.8f, Height = .7f };
        var center = new Vector3(.5f, .9f, .6f);
        View3D View(float yaw, float pitch = 0) => new(new(80, 30), new(720, 440), center, yaw, pitch, 5);
        var front = View(0);
        var back = View(MathF.PI);
        var plane = Surface.Create(front, center, new(1.8f, .7f), s, 0);
        Check(plane.Visible(back) && plane.Pick(back, back.Middle) < 6, "back of double sided plane");
        var oneSide = plane with { DoubleSided = false };
        Check(!oneSide.Visible(back) && float.IsInfinity(oneSide.Pick(back, back.Middle)), "back of one sided plane");
        Check(oneSide.Visible(front) && oneSide.Pick(front, front.Middle) < 6, "front picking");
        Check(float.IsInfinity(plane.Pick(front, front.Project(plane.At(1.1f, .5f)))), "outside picking");
        var axes = new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ };
        var r = new Random(42);
        float Range() => (float)r.NextDouble() * 2 - 1;
        for (int j = 0; j < 500; j++)
        {
            var camera = View(Range() * MathF.PI, Range() * 1.5f);
            var point = plane.At(Range() * .45f + .5f, Range() * .45f + .5f);
            var cursor = camera.Project(point);
            if (Math.Abs(Vector3.Dot(camera.Back, plane.Normal)) > .02f)
            {
                Check(camera.Intersect(cursor, center, plane.Normal, out var pos) && Vector3.Distance(point, pos) < .00015f, "projection");
                Check(float.IsFinite(plane.Pick(camera, cursor)), "oblique picking");
            }
            var axis = axes[j % 3];
            var a = axes[(j + 1) % 3];
            var b = axes[(j + 2) % 3];
            var dot = Math.Abs(Vector3.Dot(camera.Back, axis));
            if (dot > .1f)
                Check(camera.Angle(camera.Project(center + a), camera.Project(center + b), center, axis, out float angle)
                    && Math.Abs(angle - MathF.PI / 2) < .0001f, "ring direction");
            if (dot < .96f)
                Check(camera.Along(camera.Project(center - .8f * axis), center, axis, out float d) && Math.Abs(d + .8f) < .0001f, "axis translation");
            var model = s.WithAngles(new(180 * Range(), j % 5 == 0 ? 90 : 180 * Range(), 180 * Range()));
            float spin = Range() * MathF.PI;
            var rotated = model.Turn(axis, spin);
            var expected = model.Rotation * Matrix4x4.CreateFromAxisAngle(axis, spin);
            foreach (var line in axes)
                Check(Vector3.Distance(Vector3.Transform(line, expected), Vector3.Transform(line, rotated.Rotation)) < .00015f, "rotation composition");
            var screen = Surface.Create(camera, center, Vector2.One, Placement.Default, center.Y);
            Check(Vector3.Dot(screen.Normal, camera.Eye - new Vector3(0, center.Y, 0)) > 0, "billboard turned away");
        }
        Check(JsonSerializer.Deserialize<GalleryItem>("{}")!.Spatial == Placement.Default, "old gallery");
        List<GalleryItem> items = [];
        var gallery = new Gallery(root, items);
        var pet = new Carrier(CarrierKind.Minion, 1, 8003, 1, 1, "Test", true);
        gallery.Remember("test", [new() { Hash = "abc", Spatial = s }], target: pet);
        gallery.Remember("test", [new() { Hash = "abc" }]);
        var saved = JsonSerializer.Deserialize<GalleryItem[]>(JsonSerializer.Serialize(items))!;
        Check(saved.Length == 2 && saved[1].Spatial == s && saved[1].Target == pet && saved[0].Target == Carrier.Ghost, "target persistence");
        var fill = Sheet.Load(still, 1024);
        var anim = Sheet.Load(gif, 1024);
        var fixedImage = new Piece(fill, 1, .6, .9, .5, s);
        var facing = new Piece(fill, 1, .42, 1.5, -.7);
        var cfg = new Settings("Spatial", "", "");
        void Save(string file, params Piece[] images) => Package.Save(Path.Combine(root, file + ".pmp"), images, cfg);
        Save("tilt", fixedImage);
        Save("flat", fixedImage with { X = 0, Spatial = new() { Fixed = true, DoubleSided = false } });
        Save("billboard", facing with { X = 0, Size = .6, Height = .9 });
        Save("mixed", fixedImage, facing, new(anim, 1, .75, 2.2, -.2, s with { Z = -.65f, RY = 90, DoubleSided = false }));
        if (tone != null)
        {
            cfg = cfg with { Audio = GearSound.Load(tone, .3f), Loop = true };
            Save("sound", new Piece(anim, 1, 1.2, .8, 0, s), facing);
        }
        try
        {
            Save("invalid", fixedImage with { Spatial = s with { Width = float.NaN } });
            throw new Exception("accepted invalid scale");
        }
        catch (InvalidDataException) { Check(!File.Exists(Path.Combine(root, "invalid.pmp")), "bad output"); }
        Console.WriteLine("500 camera/rotation trials, persistence, single, mixed and multi-segment placement OK");
    }
}
