using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
namespace PowderGif;

// 移植自粉末制作器 Package.cs，写出部分拆成 Write，供 PMP 与 Penumbra 目录共用。
record Settings(string Name,string Author,string Description, GearSound? Audio = null, bool Loop = false, CarrierPlan? Carrier = null);
/// 画面里的一张图。X 是画面水平方向的偏移，向右为正；Height 是中心离地高度，单位米。
record Piece(Sheet Sheet,double Speed,double Size,double Height,double X=0,Placement? Spatial=null)
{
    internal Placement Pose => Spatial ?? Placement.Default;
}

static class Package
{
    /// 图片数和总段数上限。原版特效最多同时启动十来条时间线，单个文件最多 96 个粒子、66 张贴图。
    public const int MaxPieces=8,MaxSegments=60;
    internal static byte[] Edit(byte[] src,params (string key,Func<byte[],byte[]> map)[] changes)
    {
        using var ms=new MemoryStream();
        using var bw=new BinaryWriter(ms);
        var pending=changes.ToDictionary(c=>c.key,c=>c.map);
        for(int i=0;i<src.Length;){
            string tag=new string(Encoding.ASCII.GetString(src,i,4).Reverse().ToArray()).Trim('\0');
            int len=BitConverter.ToInt32(src,i+4);
            byte[] v=src[(i+8)..(i+8+len)];
            if(pending.Remove(tag,out var fn)) v=fn(v);
            bw.Write(src,i,4);bw.Write(v.Length);bw.Write(v);
            bw.Write(new byte[(-v.Length)&3]);
            i+=8+((len+3)&~3);
        }
        if(pending.Count>0)throw new InvalidDataException(L.T("模板字段缺失 ", "Missing template field: ")+pending.Keys.First());
        return ms.ToArray();
    }
    /// 把模板里唯一的 tag 块换成 n 块
    static byte[] Repeat(byte[] src,string tag,int n,Func<byte[],int,byte[]> map)
    {
        byte[] block=[];int at=-1,size=0;
        for(int i=0;i<src.Length;){
            int len=BitConverter.ToInt32(src,i+4),full=8+((len+3)&~3);
            if(new string(Encoding.ASCII.GetString(src,i,4).Reverse().ToArray()).Trim('\0')==tag){
                if(at>=0)throw new InvalidDataException(L.T("模板字段重复 ", "Duplicate template field: ")+tag);
                (at,size,block)=(i,full,src[i..(i+full)]);
            }
            i+=full;
        }
        if(at<0)throw new InvalidDataException(L.T("模板字段缺失 ", "Missing template field: ")+tag);
        using var ms=new MemoryStream();
        ms.Write(src,0,at);
        for(int k=0;k<n;k++){int index=k;ms.Write(Edit(block,(tag,v=>map(v,index))));}
        ms.Write(src,at+size,src.Length-at-size);
        return ms.ToArray();
    }
    static byte[] Curve(byte[] v,IEnumerable<(int t,float value)> keys,short kind=1)
    {
        using var buffer=new MemoryStream();
        using var bw=new BinaryWriter(buffer);
        int count=0;
        foreach(var (t,x) in keys){
            if(++count>Timing.MaxKeys || t is <0 or >=Timing.MaxEnd)throw new InvalidDataException(L.T("曲线超出游戏上限，已停止导出。", "Curve exceeds game limits. Export stopped."));
            bw.Write(checked((short)t));bw.Write(kind);bw.Write(1f);bw.Write(1f);bw.Write(x);
        }
        return Edit(v,("KeyC",_=>BitConverter.GetBytes((int)buffer.Length/16)),("Keys",_=>buffer.ToArray()));
    }
    /// 一张图要写入的内容。First 是它的第一段在整个特效里的序号。
    record Part(Piece Piece,Timing Plan,int[] Used,int First);

    static List<Part> Arrange(IReadOnlyList<Piece> pieces)
    {
        if(pieces.Count is <1 or >MaxPieces)throw new InvalidDataException(L.T($"一个模组最多放 {MaxPieces} 张图。", $"Use up to {MaxPieces} images per mod."));
        var parts=new List<Part>();
        int first=0;
        foreach(var piece in pieces){
            piece.Pose.Validate();
            if (!double.IsFinite(piece.Size) || piece.Size <= 0 || !double.IsFinite(piece.X) || !double.IsFinite(piece.Height))
                throw new InvalidDataException(L.T("图片参数无效，请重置摆放。", "Invalid image values. Reset the placement."));
            var plan=piece.Pose.Fx.Plan(Timing.Plan(piece.Sheet.Delays,piece.Speed));
            // 高速时整段可能都快过 30 fps 而显示不到，这样的段不写入
            var used=plan.Keys.Select(k=>k.Frame/piece.Sheet.PerPart).Distinct().ToArray();
            if(piece.Pose.Fx.Emitting && used.Length>1)
                throw new InvalidDataException(L.T(
                    "发射模式仅支持静态图和不超过 127 帧的动图，请关闭发射模式或换较短的图。",
                    "Emitter mode supports still images and animations up to 127 frames. Turn it off or use a shorter image."));
            parts.Add(new(piece,plan,used,first));
            first+=used.Length;
        }
        if(first>MaxSegments)throw new InvalidDataException(L.T($"动图帧数太多，合计 {first} 段，上限 {MaxSegments} 段。请减少图片，或换帧数少的。", $"{first} segments exceed the limit of {MaxSegments}. Use fewer images or shorter animations."));
        return parts;
    }

    /// 每张图一条时间线、一个发射器、一个面片模型，各自循环。只有一张图时与单图写法相同。
    static byte[] Build(byte[] src,List<Part> parts,Func<int,string> path, Settings settings, string soundPath)
    {
        int total=parts.Sum(p=>p.Used.Length),many=parts.Count;
        int tracks=many+(settings.Audio==null?0:1);
        int ticks=settings.Audio==null?0:Math.Max(2,checked((int)Math.Ceiling(settings.Audio.Seconds*30)));
        if(ticks>32767)throw new InvalidDataException(L.T("音频过长，请先剪辑。","Audio is too long. Trim it first."));
        // 镜头模式仍共用一块旋转平面。固定模式的位移写进粒子，旋转写进面片。发射模式把起点写进发射器。
        double anchor=Billboard.Anchor(parts.Where(p=>!p.Piece.Pose.Fixed && !p.Piece.Pose.Fx.Emitting).Select(p=>p.Piece.Height));
        var bindings=parts.Select(p=>p.Piece.Pose).Where(p=>p.Fixed || p.Fx.BindId>0 || p.Fx.Emitting)
            .Select(p=>p.Fx.BindId).Distinct().ToList();
        int emitting=parts.Count(p=>p.Piece.Pose.Fx.Emitting);
        byte[] Int(int n)=>BitConverter.GetBytes(n);
        byte[] Emitter(byte[] v,Part p)
        {
            var fx=p.Piece.Pose.Fx;
            if(fx.Emitting){
                int limit=fx.EmitChildren(emitting);
                return Edit(v,
                    ("Life",x=>Edit(x,("Val",_=>BitConverter.GetBytes(-1f)))),
                    ("ClCn",_=>Int(limit)),("PrCn",_=>Int(1)),
                    ("CrC",x=>Curve(x,[(0,1f)])),("CrI",x=>Curve(x,[(0,(float)fx.EmitInterval)])),
                    ("Pos",x=>Edit(x,("X",a=>Curve(a,[(0,(float)p.Piece.X)])),
                        ("Y",a=>Curve(a,[(0,(float)p.Piece.Height)])),("Z",a=>Curve(a,[(0,p.Piece.Pose.Z)])))),
                    ("ItPr",x=>Edit(x,("TgtB",_=>Int(p.First)),("CrTm",_=>Int(0)),("PICd",_=>Int(fx.EmitTrail?0:2)))));
            }
            int count=p.Used.Length;
            v=Edit(v,("Life",x=>Life(x,p)));
            if(total==1)return v;
            // ClCn 是同时存活的粒子上限，模板为 1。不放宽的话只有第一段会被创建。
            v=Edit(v,("PrCn",_=>Int(count)),("ClCn",_=>Int(count)));
            // 原版的写法：第 k 块包含前 k 项
            return Repeat(v,"ItPr",count,(x,n)=>Join(n+1,k=>Edit(x,("TgtB",_=>Int(p.First+k)))));
        }
        byte[] Line(byte[] v,int n)
        {
            // Only one sound track per scene. Index 1 stays reserved for the original trigger.
            if(n==many)return Edit(v,("LpEd",_=>Int(settings.Loop?ticks:0)),
                ("Item",x=>Edit(x,("EdTm",_=>Int(ticks)),("EmNo",_=>Int(n)))));
            var pose=parts[n].Piece.Pose;
            if(pose.Fixed || pose.Fx.BindId>0 || pose.Fx.Emitting){
                int binder=2+bindings.IndexOf(pose.Fx.BindId);
                v=Edit(v,("BnNo",_=>Int(binder)),("Item",x=>Edit(x,("BdNo",_=>Int(binder)))));
            }
            if(pose.Fx.Emitting)
                return Edit(v,("LpEd",_=>Int(0)),("Item",x=>n==0?Edit(x,("EdTm",_=>Int(-1))):Edit(x,("EdTm",_=>Int(-1)),("EmNo",_=>Int(n)))));
            byte[] End(byte[] _)=>Int(parts[n].Plan.End);
            return Edit(v,("LpEd",End),("Item",x=>n==0?Edit(x,("EdTm",End)):Edit(x,("EdTm",End),("EmNo",_=>Int(n)))));
        }
        // 模板的 1 号时间线留给原有的触发器，新增的从 2 号开始
        byte[] Schedule(byte[] v)
        {
            byte[] prefix=[];
            v=Repeat(Edit(v,("ItCn",_=>Int(tracks))),"Item",tracks,(x,n)=>
                prefix=Join(n+1,k=>Edit(x,("TlNo",_=>Int(k==0?0:k+1)),("StTm",_=>Int(k<many?parts[k].Piece.Pose.Fx.Start:0)))));
            // Each Trgr contains all scheduled Item rows, then the original cumulative trigger rows.
            // Replace only the template's first Item row, preserving all 12 trigger targets.
            using var result=new MemoryStream();
            using var writer=new BinaryWriter(result);
            for(int i=0;i<v.Length;){
                int length=BitConverter.ToInt32(v,i+4),full=8+((length+3)&~3);
                if(v.AsSpan(i,4).SequenceEqual("rgrT"u8)){
                    int first=prefix.Length/tracks;
                    if(!v.AsSpan(i+8,length).StartsWith(Edit(prefix[..first],("StTm",_=>Int(0)))))
                        throw new InvalidDataException(L.T("触发器模板不匹配","Unexpected trigger prefix"));
                    writer.Write("rgrT"u8);
                    writer.Write(length+prefix.Length-first);
                    writer.Write(prefix);
                    writer.Write(v,i+8+first,full-8-first);
                }else writer.Write(v,i,full);
                i+=full;
            }
            return result.ToArray();
        }
        byte[] Board(byte[] v,int n)
        {
            var piece=parts[n].Piece;
            return Edit(v,("VDrw",x=>{
                x=(byte[])x.Clone();
                var pose=piece.Pose;
                var rotation=pose.Rotation;
                void Put(int at,double value)=>BitConverter.TryWriteBytes(x.AsSpan(at,2),(Half)value);
                void Direction(int at,Vector3 axis)
                {
                    var dir=Vector3.TransformNormal(axis,rotation);
                    for(int k=0;k<3;k++) x[at+k]=(byte)Math.Clamp(MathF.Round((dir[k]+1)*127.5f),0,255);
                }
                for(int i=0;i<x.Length;i+=36){
                    float u=(float)BitConverter.ToHalf(x,i)*pose.Width, h=(float)BitConverter.ToHalf(x,i+2)*pose.Height;
                    for(int channel=20;channel<36;channel+=4){
                        if(pose.FlipX)Put(i+channel,-(float)BitConverter.ToHalf(x,i+channel));
                        if(pose.FlipY)Put(i+channel+2,-(float)BitConverter.ToHalf(x,i+channel+2));
                    }
                    if(!pose.Fixed && !pose.Fx.Emitting){
                        Put(i,u+piece.X/piece.Size);
                        Put(i+2,h+(piece.Height-anchor)/piece.Size);
                    }else if(!pose.Fixed){
                        Put(i,u);Put(i+2,h);
                    }else{
                        var point=Vector3.Transform(new Vector3(u,h,0),rotation);
                        Put(i,point.X);Put(i+2,point.Y);Put(i+4,point.Z);
                        Direction(i+8,Vector3.UnitZ);
                        Direction(i+12,Vector3.UnitX);
                    }
                }
                return x;
            }));
        }
        return Edit(src,("AVFX",root=>{
            root=Edit(root,("PrCn",_=>Int(total)),("TxCn",_=>Int(total)));
            if(bindings.Count>0) root=AddLocalBinder(root,bindings);
            root=Lines(root,tracks,Line);
            root=Repeat(root,"Emit",tracks,(v,n)=>n==many?GearSound.Emitter(soundPath,ticks):Emitter(v,parts[n]));
            if(tracks>1 || parts[0].Piece.Pose.Fx.Start>0)
                root=Edit(root,("Schd",Schedule),("EmCn",_=>Int(tracks)),("TlCn",v=>Int(BitConverter.ToInt32(v)+tracks-1)));
            if(many>1){
                root=Edit(root,("MdCn",_=>Int(many)));
                root=Repeat(root,"Modl",many,Board);
            }
            else if(parts[0].Piece.X!=0 || parts[0].Piece.Pose!=Placement.Default)root=Edit(root,("Modl",v=>Board(v,0)));
            root=Repeat(root,"Ptcl",total,(v,n)=>{
                int at=parts.FindLastIndex(p=>p.First<=n);
                v=Particle(v,parts[at],n-parts[at].First,anchor);
                if(total>1)v=Edit(v,("TC1",x=>Edit(x,("TLst",_=>[(byte)n]))));
                return many==1?v:Edit(v,("Data",x=>Edit(x,("MdNo",_=>[(byte)at]))));
            });
            return Repeat(root,"Tex",total,(_,n)=>Encoding.ASCII.GetBytes(path(n)+"\0"));
        }));
    }
    // Keep binders 0/1 for original triggers, billboards and sound. A local image must
    // inherit the carrier orientation on spawn and while the effect is running.
    // FFXIV resolves skeleton attachments by numeric BPID (with BPTP = 3).
    static byte[] AddLocalBinder(byte[] root,List<int> bindings)
    {
        int count=0;
        for(int i=0;i<root.Length;){
            int end=i+8+((BitConverter.ToInt32(root,i+4)+3)&~3);
            if(root.AsSpan(i,4).SequenceEqual("dniB"u8) && ++count==2){
                var copy=Join(bindings.Count,k=>{
                    int id=bindings[k];
                    return Edit(root[i..end],("Bind",b=>Edit(b,("bStG",_=>[0]),("bFTO",_=>[255]),
                        ("PrpS",s=>id==0?s:Edit(s,("BPTP",_=>BitConverter.GetBytes(3)),
                            ("BPID",_=>BitConverter.GetBytes(id)))))));
                });
                byte[] result=[..root.AsSpan(0,end),..copy,..root.AsSpan(end)];
                return Edit(result,("BdCn",_=>BitConverter.GetBytes(2+bindings.Count)));
            }
            i=end;
        }
        throw new InvalidDataException(L.T("缺少载体绑定", "Missing target binder"));
    }

    static byte[] Join(int n,Func<int,byte[]> make)
    {
        using var ms=new MemoryStream();
        for(int k=0;k<n;k++)ms.Write(make(k));
        return ms.ToArray();
    }
    /// 改写第一条时间线，其余的加在所有时间线之后，不影响原有序号
    static byte[] Lines(byte[] root,int n,Func<byte[],int,byte[]> map)
    {
        byte[]? block=null;int end=0;
        for(int i=0;i<root.Length;){
            int full=8+((BitConverter.ToInt32(root,i+4)+3)&~3);
            if(new string(Encoding.ASCII.GetString(root,i,4).Reverse().ToArray()).Trim('\0')=="TmLn"){block??=root[i..(i+full)];end=i+full;}
            i+=full;
        }
        if(block==null)throw new InvalidDataException(L.T("模板字段缺失 TmLn", "Missing template field: TmLn"));
        using var ms=new MemoryStream();
        ms.Write(root,0,end);
        for(int k=1;k<n;k++){int index=k;ms.Write(Edit(block,("TmLn",v=>map(v,index))));}
        ms.Write(root,end,root.Length-end);
        return Edit(ms.ToArray(),("TmLn",v=>map(v,0)));
    }
    static byte[] Life(byte[] v,Part p)=>Edit(v,("Val",_=>BitConverter.GetBytes((float)p.Plan.End)));

    static byte[] Chunk(string tag,byte[] payload)
    {
        byte[] head=new byte[8];
        for(int i=0;i<tag.Length;i++) head[tag.Length-1-i]=(byte)tag[i];
        BitConverter.TryWriteBytes(head.AsSpan(4,4),payload.Length);
        return [..head,..payload,..new byte[(-payload.Length)&3]];
    }
    static byte[] AppendRandom(byte[] axis3,params (string Tag,float Value)[] extras)
    {
        byte[]? sample=null;
        Edit(axis3,("X",x=>sample=x));
        using var ms=new MemoryStream();
        ms.Write(axis3);
        foreach(var (tag,value) in extras)
            if(value>0) ms.Write(Chunk(tag,Edit(Curve(sample!,[(0,value)]),("RanT",_=>BitConverter.GetBytes(0)),("BvPo",_=>BitConverter.GetBytes(0)))));
        return ms.ToArray();
    }

    /// 第 n 段的粒子，从自己的第一帧显示到下一段的第一帧
    static byte[] Particle(byte[] v,Part p,int n,double height)
    {
        var sheet=p.Piece.Sheet;
        var fx=p.Piece.Pose.Fx;
        List<(int Time,int Frame)> Own(int part)=>p.Plan.Keys.Where(k=>k.Frame/sheet.PerPart==p.Used[part]).ToList();
        var own=Own(n);
        byte[] Size(byte[] x)=>Curve(x,[(0,(float)p.Piece.Size)]);
        byte[] Scale(byte[] x)=>Curve(x,[(0,(float)sheet.Inner/sheet.Side)]);
        byte[] Scroll(byte[] x,bool horizontal){
            IEnumerable<(int Time,int Frame)> list=own;
            bool repeat=fx.Emitting && own.Count>1;
            if(repeat && own.Count<Timing.MaxKeys && p.Plan.End<Timing.MaxEnd)
                list=own.Append((p.Plan.End,own[0].Frame));
            var c=Curve(x,list.Select(k=>{
                var r=sheet.Rect(k.Frame);
                return (k.Time,((horizontal?r.X:r.Y)+sheet.Inner*.5f)/sheet.Side-.5f);
            }),2);
            return repeat?Edit(c,("BvPo",_=>BitConverter.GetBytes(1))):c;
        }
        v=Edit(v,("Life",x=>Life(x,p)),
            ("UvSt",u=>Edit(u,
                ("Scl",x=>Edit(x,("X",Scale),("Y",Scale))),
                ("Scr",x=>Edit(x,("X",a=>Scroll(a,true)),("Y",a=>Scroll(a,false)))))),
            ("Scl",x=>Edit(x,("X",Size),("Y",Size),("Z",Size))),
            ("Pos",x=>Edit(x,("Y",a=>Curve(a,[(0,(float)height)])))));
        if(p.Piece.Pose is { Fixed:true } pose)
        {
            // Z-normal model in the carrier's coordinates. Do not bias depth towards the camera.
            v=Edit(v,("RBDT",_=>BitConverter.GetBytes(2)),("CulT",_=>BitConverter.GetBytes(pose.DoubleSided?0:1)),
                ("DpOf",_=>BitConverter.GetBytes(0f)),
                ("Pos",x=>Edit(x,("X",a=>Curve(a,[(0,(float)p.Piece.X)])),
                    ("Y",a=>Curve(a,[(0,(float)p.Piece.Height)])),("Z",a=>Curve(a,[(0,pose.Z)])))));
        }
        if(fx!=new Effects()){
            v=Edit(v,("RMT",_=>BitConverter.GetBytes(fx.Blend)),
                ("Col",c=>Edit(c,("Bri",a=>Curve(a,[(0,fx.Glow)])),("SclA",a=>Curve(a,[(0,fx.Alpha)])))));
            if(fx.Emitting){
                int life=fx.EmitLife;
                int fadeIn=Math.Max(2,life/8), fadeOut=Math.Max(fadeIn+1,life-life/4);
                float stagger=MathF.Min(.2f,fx.EmitDistance*.1f);
                v=Edit(v,
                    ("Life",x=>Edit(x,("Val",_=>BitConverter.GetBytes((float)life)),("ValR",_=>BitConverter.GetBytes(MathF.Round(life*.15f))))),
                    ("DpOf",_=>BitConverter.GetBytes(0f)),
                    ("Col",c=>Edit(c,("A",a=>Curve(a,[(0,0f),(fadeIn,1f),(fadeOut,1f),(life,0f)])))),
                    ("Pos",x=>AppendRandom(Edit(x,("X",a=>Curve(a,[(0,0f)])),
                        ("Y",a=>Curve(a,[(0,0f),(life,fx.EmitDirection*fx.EmitDistance)])),
                        ("Z",a=>Curve(a,[(0,0f)]))),("XR",fx.EmitSpread),("YR",stagger),("ZR",fx.EmitSpread))),
                    ("Scl",x=>AppendRandom(Edit(x,("ACTR",_=>BitConverter.GetBytes(1))),("XR",(float)p.Piece.Size*.15f))));
                if(fx.Turns!=0){
                    int period=Math.Clamp((int)MathF.Round(fx.Seconds*30f),2,Timing.MaxEnd-1);
                    v=Edit(v,("Rot",x=>AppendRandom(Edit(x,("Z",a=>Edit(Curve(a,[(0,0f),(period,MathF.Tau*fx.Turns)]),("BvPo",_=>BitConverter.GetBytes(2))))),("ZR",MathF.PI))));
                }
            }else if(fx.Motion){
                int period=fx.Period(p.Plan.End);
                byte[] Wave(byte[] a,Func<float,float> sample){
                    int steps=Math.Min(96,period);
                    var values=Enumerable.Range(0,steps+1).Select(j=>(int)Math.Round(j*(double)period/steps));
                    return Edit(Curve(a,values.Select(t=>(t,sample((float)t/period)))),("BvPo",_=>BitConverter.GetBytes(1)));
                }
                var origin=p.Piece.Pose.Fixed?new Vector3((float)p.Piece.X,(float)p.Piece.Height,p.Piece.Pose.Z):new Vector3(0,(float)height,0);
                byte[] ScaleAt(byte[] a)=>Wave(a,t=>(float)p.Piece.Size*(1+fx.Pulse*fx.Wave(t)));
                v=Edit(v,("Pos",x=>Edit(x,("X",a=>Wave(a,t=>fx.Position(origin,t).X)),
                        ("Y",a=>Wave(a,t=>fx.Position(origin,t).Y)),("Z",a=>Wave(a,t=>fx.Position(origin,t).Z)))),
                    ("Scl",x=>Edit(x,("X",ScaleAt),("Y",ScaleAt),("Z",ScaleAt))),
                    ("Rot",x=>Edit(x,("Z",a=>Wave(a,t=>MathF.Tau*fx.Turns*t)))));
            }
        }
        if(p.Used.Length==1)return v;
        var keys=new List<(int,float)>();
        if(own[0].Time>0)keys.Add((0,0));
        keys.Add((own[0].Time,1));
        if(n+1<p.Used.Length)keys.Add((Own(n+1)[0].Time,0));
        return Edit(v,("Col",x=>Edit(x,("A",a=>Curve(a,keys,2)))));
    }
    static byte[] Read(ZipArchive z,string name){
        using var source=z.GetEntry(name)!.Open();
        using var ms=new MemoryStream();source.CopyTo(ms);return ms.ToArray();
    }
    /// 依次写出模组的全部文件，meta.json 放在最后。每次使用新的 stamp，游戏就不会沿用旧特效的缓存。
    static void Write(Func<string,CompressionLevel,Stream> create,IReadOnlyList<Piece> pieces,Settings s,Guid id,Guid stamp,string sprite)
    {
        using var stub=new ZipArchive(typeof(Package).Assembly.GetManifestResourceStream("PowderGif.gear.zip")!);
        var meta=JsonNode.Parse(Read(stub,"meta.json"))!;
        var parts=Arrange(pieces);
        var textures=parts.SelectMany(p=>p.Used.Select(u=>(p.Piece.Sheet,Part:u))).ToArray();
        string Tex(int n)=>$"vfx/custom/gif_{stamp:N}/{n}.atex";
        string Texture(int n)=>n==0?sprite:$"{sprite}_{n}";
        meta["Identifier"]=id.ToString();meta["Name"]=s.Name;meta["Author"]=s.Author;
        meta["Description"]=s.Description;
        meta["Version"]="1.0.0";meta["LastWrite"]=DateTime.UtcNow.ToString("O");
        var files=meta["DefaultData"]!["Files"]!.AsObject();
        if(s.Carrier is { } target)
        {
            // Start from an empty mapping. A minion or normal outfit must not redirect e0137.
            files.Clear();
            meta["DefaultData"]!["Manipulations"]=target.Changes.DeepClone();
            foreach(var (path,bytes) in target.Models)
            {
                var model=$"effect/{sprite}_{Path.GetFileName(path)}";
                files[path]=model.Replace('/', '\\');
                Put(model,CompressionLevel.Fastest,o=>o.Write(bytes));
            }
            if(target.UseNecks)
                foreach(var race in new[]{"1501","1701","1801"})
                {
                    var neck=$"c{race}b0002_top.mdl";
                    files[$"chara/human/c{race}/obj/body/b0002/model/{neck}"]=$@"effect\{sprite}_{neck}";
                    Put($"effect/{sprite}_{neck}",CompressionLevel.Optimal,o=>o.Write(Read(stub,"models/"+neck)));
                }
        }
        string soundPath=$"sound/vfx/powder_{stamp:N}/track.scd";
        if(s.Audio!=null)files[soundPath]=$@"effect\{sprite}.scd";
        files[s.Carrier?.Effect ?? Effect]=$@"effect\{sprite}.avfx";
        for(int n=0;n<textures.Length;n++)files[Tex(n)]=$@"effect\{Texture(n)}.atex";
        void Put(string name,CompressionLevel level,Action<Stream> write){using var o=create(name,level);write(o);}
        foreach(var entry in stub.Entries){
            string name=entry.FullName;
            if(name=="meta.json")continue;
            if(name.EndsWith(".avfx"))Put($"effect/{sprite}.avfx",CompressionLevel.Optimal,o=>o.Write(Build(Read(stub,name),parts,Tex,s,soundPath)));
            else if(s.Carrier==null)Put(name,CompressionLevel.Optimal,o=>{using var input=entry.Open();input.CopyTo(o);});
        }
        for(int n=0;n<textures.Length;n++){var (sheet,part)=textures[n];Put($"effect/{Texture(n)}.atex",CompressionLevel.Fastest,o=>sheet.WriteTexture(o,part));}
        if(s.Audio!=null)Put($"effect/{sprite}.scd",CompressionLevel.Fastest,o=>o.Write(s.Audio.Bytes));
        Put("meta.json",CompressionLevel.Optimal,o=>o.Write(Encoding.UTF8.GetBytes(meta.ToJsonString())));
    }
    const string Effect="chara/equipment/e0137/vfx/eff/ve0001.avfx";

    public static void Save(string dest,IReadOnlyList<Piece> pieces,Settings s)
    {
        var id=Guid.NewGuid();
        var tmp=dest+"."+id.ToString("N")+".tmp";
        try{
            using(var zip=ZipFile.Open(tmp,ZipArchiveMode.Create))
                Write((name,level)=>zip.CreateEntry(name,level).Open(),pieces,s,id,id,"sprite");
            using(var verify=ZipFile.OpenRead(tmp))
                Verify(Encoding.UTF8.GetString(Read(verify,"meta.json")),f=>verify.GetEntry(f)?.Length??0);
            File.Move(tmp,dest,true);
        }finally{if(File.Exists(tmp)) File.Delete(tmp);}
    }
    static void Verify(string meta,Func<string,long> length)
    {
        foreach(var kv in JsonNode.Parse(meta)!["DefaultData"]!["Files"]!.AsObject())
            if(length(kv.Value!.GetValue<string>().Replace('\\','/'))==0)throw new InvalidDataException(L.T("文件映射不完整", "Incomplete file mapping"));
    }

    /// 在 Penumbra 模组根目录下新建名为 name 的模组，重名时加序号，返回目录名与标识。
    public static (string Directory,Guid Id) Install(string root,string name,IReadOnlyList<Piece> pieces,Settings s)
    {
        var dir=Path.Combine(root,name);
        for(int n=2;Directory.Exists(dir)||File.Exists(dir);n++)dir=Path.Combine(root,$"{name} ({n})");
        var id=Guid.NewGuid();
        Directory.CreateDirectory(dir);
        try{WriteFolder(dir,pieces,s,id);}
        catch{Directory.Delete(dir,true);throw;}
        return (Path.GetFileName(dir),id);
    }

    /// 该目录是否仍是本插件装的那个模组
    public static bool Owns(string dir,Guid id)
    {
        try{
            var file=Path.Combine(dir,"meta.json");
            return File.Exists(file) && Guid.TryParse(JsonNode.Parse(File.ReadAllText(file))?["Identifier"]?.GetValue<string>(),out var found) && found==id;
        }catch(Exception){return false;}
    }

    /// 原地更新。旧特效文件等 Penumbra 重载后再由 Clean 删除。
    public static void Update(string dir,Guid id,IReadOnlyList<Piece> pieces,Settings s)
    {
        if(!Owns(dir,id))throw new InvalidDataException(L.T("模组目录已变更，请安装为新模组。", "Mod directory changed. Install as a new mod."));
        WriteFolder(dir,pieces,s,id);
    }
    static void WriteFolder(string dir,IReadOnlyList<Piece> pieces,Settings s,Guid id)
    {
        var stamp=Guid.NewGuid();
        var sprite=$"sprite_{stamp:N}";
        var meta=Path.Combine(dir,"meta.json");
        var tmp=meta+"."+stamp.ToString("N")+".tmp";
        try{
            Write((name,_)=>{
                if(name=="meta.json")return File.Create(tmp);
                var path=Path.Combine(dir,name);
                if(!name.StartsWith("effect/") && File.Exists(path))return Stream.Null; // 模型和材质不随 GIF 变化
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                return File.Create(path);
            },pieces,s,id,stamp,sprite);
            Verify(File.ReadAllText(tmp),f=>new FileInfo(Path.Combine(dir,f)) is {Exists:true} i?i.Length:0);
            File.Move(tmp,meta,true);
        }catch{
            if(File.Exists(tmp))File.Delete(tmp);
            var effect=Path.Combine(dir,"effect");
            if(Directory.Exists(effect))foreach(var f in Directory.GetFiles(effect,sprite+"*"))File.Delete(f);
            throw;
        }
    }

    /// 删除 meta.json 不再引用的旧特效文件，只碰本插件命名的 sprite_*。
    public static void Clean(string dir)
    {
        var used=JsonNode.Parse(File.ReadAllText(Path.Combine(dir,"meta.json")))!["DefaultData"]!["Files"]!.AsObject()
            .Select(kv=>Path.GetFileName(kv.Value!.GetValue<string>())).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var f in Directory.GetFiles(Path.Combine(dir,"effect"),"sprite_*.*"))
            if(!used.Contains(Path.GetFileName(f)))
                try{File.Delete(f);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
}
