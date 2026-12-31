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
        var pivot = new TransformState(new(1, 1, 0), 1, new() { Fixed = true });
        var moved = new TransformState(new(2, 2, 1), 2, new() { Fixed = true, RY = 90, Z = 1, Width = 2 });
        var neighbor = new TransformState(new(2, 1, 0), .5f, new() { Fixed = true, RZ = 30 });
        var turned = neighbor.Follow(pivot, moved);
        Check(Vector3.Distance(turned.Center, new(2, 2, -1)) < .001f && turned.Size == 1 && turned.Pose.Width == 2, "group offsets");
        Check(Vector3.Distance(Vector3.TransformNormal(Vector3.UnitZ, turned.Pose.Rotation), Vector3.UnitX) < .001f, "group orientation");
        Check(Vector3.Distance(turned.Follow(moved, pivot).Center, neighbor.Center) < .001f, "inverse group edit");
        var billboard = (neighbor with { Pose = Placement.Default }).Follow(pivot, moved);
        Check(billboard.Center == new Vector3(4, 2, 0) && !billboard.Pose.Fixed, "billboard isolation");
        var undo = new SceneHistory();
        Check(!undo.Record(new()) && !undo.CanUndo, "empty history");
        Check(undo.Record(new Scene { Name="test", Layers=[new Spec("a",1,1,0,1,1) { Spatial=s }] }), "capture edit");
        Check(undo.Undo().Layers.Count==0 && undo.CanRedo, "undo import");
        undo.Remap("a","b");
        Check(undo.Redo().Layers[0].Source=="b", "redo after gallery remap");
        undo.Undo();
        undo.Record(new Scene { Name="branch" });
        Check(!undo.CanRedo, "redo invalidation");
        for(int n=0;n<100;n++) undo.Record(new Scene {Name=n.ToString()});
        int undos=0;
        while(undo.CanUndo) { undo.Undo(); undos++; }
        Check(undos==79, "history cap");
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
        var ortho = new View3D(new(0,0),new(800,600),center,.45f,.4f,4,true);
        var orthoPoint = plane.At(.2f,.75f);
        Check(ortho.Intersect(ortho.Project(orthoPoint),plane.Center,plane.Normal,out var hit) && Vector3.Distance(orthoPoint,hit)<.001f, "ortho hit");
        Check(plane.InsideBox(ortho,Vector2.Zero,new(800,600)) && !plane.InsideBox(ortho,new(399,299),new(401,301)), "marquee");
        var special = s with { Group=1, FlipX=true, FlipY=true, Fx=new Effects { Bone="j_te_l", Delay=.5f, Pulse=.35f, Bob=.25f,
            Glow=3, Alpha=.4f, Blend=2, Orbit=1, Turns=-1, Seconds=4 } };
        var example = new Scene { Name="双星 · Orbit", Selected=0 };
        foreach (int side in new[]{-1,1})
            example.Layers.Add(new Spec(still,1,.26f,.95f*side,1.05f,1) { Spatial=new Placement {
                Fixed=true, Group=1, FlipX=side<0, Fx=new Effects { Orbit=1, Turns=side, Bob=.12f, Pulse=.16f, Seconds=6 } } });
        example.Layers.Add(new Spec(still,1,.43f,0,1.05f,1){Spatial=new Placement { Fx=new Effects { Pulse=.08f, Seconds=3, Delay=.4f } }});
        string sample = Path.Combine(root,"Orbit.powder");
        Project.Save(sample,example,t=>t.Source);
        var reopened=Project.Open(sample,root);
        Check(reopened.Layers.Count==3 && reopened.Layers.Select(l=>l.Source).Distinct().Count()==1 &&
            reopened.Layers[0].Spatial==example.Layers[0].Spatial, "grouped orbit project");
        var stale = Directory.CreateDirectory(Path.Combine(root, "projects", "stale")).FullName;
        Project.Clean(root, [reopened.Layers[0].Source]);
        Check(!Directory.Exists(stale) && File.Exists(reopened.Layers[0].Source), "project cleanup");
        Save("custombind", fixedImage with { Spatial = special with { Fx = special.Fx with { Bone = "25" } } });
        var fall = new Placement { Z = .4f, Fx = new Effects { EmitMode = 1, EmitRate = 6, EmitSpread = 1.5f, EmitSpeed = 1f, EmitDistance = 2.4f, EmitTrail = true, Alpha = .8f } };
        var rise = new Placement { Fixed = true, Z = -.5f, RY = 30, Fx = new Effects { EmitMode = 2, EmitRate = 5, EmitSpread = .8f, EmitSpeed = .6f, EmitDistance = 1.8f, EmitTrail = false, Turns = 1, Seconds = 2, Bone = "j_te_l" } };
        var showerScene = new Scene { Name = "雨落", Layers = [new Spec(still, 1, .3f, .5f, 2.5f, 1) { Spatial = fall }, new Spec(still, 1, .25f, -.4f, .3f, 1) { Spatial = rise }] };
        var showerArchive = Path.Combine(root, "Shower.powder");
        Project.Save(showerArchive, showerScene, t => t.Source);
        var showerLoaded = Project.Open(showerArchive, root);
        Check(showerLoaded.Layers[0].Spatial == fall && showerLoaded.Layers[1].Spatial == rise, "emitter project persistence");
        Save("shower", new Piece(fill, 1, .3, 2.5, .5, fall), new Piece(fill, 1, .25, .3, -.4, rise), fixedImage);
        try
        {
            Save("longemit", new Piece(anim, 1, .5, 2, 0, fall));
            throw new Exception("accepted multi-segment emitter");
        }
        catch (InvalidDataException) { Check(!File.Exists(Path.Combine(root, "longemit.pmp")), "rejected multi-segment emitter"); }
        Save("orbit",reopened.Layers.Select(l=>new Piece(fill,l.Speed,l.Size,l.Height,l.X,l.Spatial)).ToArray());
        Save("singleFX",fixedImage with {Spatial=special});
        Save("tilt", fixedImage);
        Save("flat", fixedImage with { X = 0, Spatial = new() { Fixed = true, DoubleSided = false } });
        Save("billboard", facing with { X = 0, Size = .6, Height = .9 });
        Save("mixed", fixedImage, facing, new(anim, 1, .75, 2.2, -.2, s with { Z = -.65f, RY = 90, DoubleSided = false }));
        if (tone != null)
        {
            var scene = new Scene { Name="工程", Target=pet, Selected=1, Audio=new(tone,"Test",.3f,true),
                Layers=[new Spec(gif,1,1,1,1,1){Spatial=special},new Spec(gif,1,1,0,1,1){Spatial=special with {FlipY=false}}] };
            string path=Path.Combine(root,"scene.powder");
            Project.Save(path,scene,t=>t.Source);
            var loaded=Project.Open(path,root);
            Check(loaded.Target==pet && loaded.Selected==1 && loaded.Layers[0].Spatial==special && loaded.Layers[1].Spatial.Group==1 &&
                loaded.Layers[0].Source==loaded.Layers[1].Source && loaded.Layers[0].Source!=gif &&
                File.ReadAllBytes(loaded.Layers[0].Source).SequenceEqual(File.ReadAllBytes(gif)) &&
                loaded.Audio!.Loop && File.ReadAllBytes(loaded.Audio.Source).SequenceEqual(File.ReadAllBytes(tone)), "portable archive");
            cfg = cfg with { Audio = GearSound.Load(tone, .3f), Loop = true };
            Save("effects", fixedImage with { Spatial=special }, new Piece(anim,1,1,.8,1,special with { Fx=special.Fx with { Bone="j_kao",Delay=1 } }), facing);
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
