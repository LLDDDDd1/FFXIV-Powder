global using System;
global using System.IO;
global using System.Linq;
global using System.Collections.Generic;
global using System.Threading;
global using System.Threading.Tasks;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PowderGif;

// 移植自粉末制作器 Sheet.cs，图集改存为预乘 BGRA 字节，不再依赖 WPF。

record Timing(int End, List<(int Time,int Frame)> Keys, int Cycles)
{
    // 游戏把每条曲线的关键帧数当成有符号单字节读取，超过 127 会死循环或写坏内存。
    // 关键帧时间只保留 14 位，0x3FFF 又被原版当作“无限”，所以结束时间不超过 16383。
    public const int MaxKeys=127,MaxEnd=0x3FFF;

    public static Timing Plan(int[] delays,double speed)
    {
        double ticks = delays.Sum(x=>(double)x)*.03/speed;
        if (ticks>MaxEnd) throw new InvalidDataException(L.T($"单轮超过 {MaxEnd/30} 秒，请提高速度或缩短 GIF。", $"Loop exceeds {MaxEnd/30} s. Increase speed or shorten the animation."));
        int cycles=1;
        // Repeat short cycles to distribute fractional ticks without accumulating drift.
        for(int n=2;n<=10 && n*ticks<=MaxEnd && n*delays.Length<=MaxKeys;n++)
            if(Error(n)+1e-7<Error(cycles)) cycles=n;
        double Error(int n)=>Math.Abs(Math.Round(n*ticks)/n-ticks);
        int end=Math.Max(2,(int)Math.Round(cycles*ticks));
        var keys=new List<(int,int)>();
        double t=0;
        for(int n=0;n<cycles;n++)
        for(int i=0;i<delays.Length;i++){
            int start=(int)Math.Round(t,MidpointRounding.AwayFromZero);
            t+=delays[i]*.03/speed;
            if(start<end && (keys.Count==0 || keys[^1].Item1!=start)) keys.Add((start,i));
        }
        return new(end,keys,cycles);
    }
}

/// Foot 是所有帧里最低的可见像素在原图高度中的位置，1 表示贴着下边缘。
/// 不超过 127 帧用一张 BGRA 图集（Atlas）。更长的分成多段，每段一张 BC7 图集（Packed，含各级 mip），由多个粒子接力显示。
record Sheet(int Width,int Height,int[] Delays,int Side,int Columns,int Cell,int Pad,byte[] Atlas,int SourceCount,float Foot,byte[][]? Packed=null)
{
    // 原版特效单个发射器最多带 29 个粒子，16 段留有余量。每段最多 11×11 格，不超过曲线上限。
    public const int MaxParts=16,MaxColumns=11,MaxFrames=MaxParts*MaxColumns*MaxColumns;
    public int Parts=>Packed?.Length??1;
    public int PerPart=>Packed==null?Count:Columns*Columns;
    public int Count=>Delays.Length;
    public int Inner=>Cell-2*Pad;
    /// 第 i 帧在所属图集里的位置
    public Rectangle Rect(int i){i%=PerPart;return new(i%Columns*Cell+Pad,i/Columns*Cell+Pad,Inner,Inner);}

    public static Sheet Load(string path,int limit,IProgress<int>? progress=null,CancellationToken ct=default,double brightness=1)
    {
        using var frames=Frames.Open(path);
        int w=frames.Width,h=frames.Height;
        int[] delays=frames.Delays;
        int source=delays.Length;
        (int[] keep,delays)=Thin(delays,MaxFrames);
        int count=keep.Length;
        if(count==1) limit=Math.Min(limit,2048); // 静态图不压缩，面片只有两米，再大只增加体积
        bool split=count>Timing.MaxKeys;
        double need=(Math.Max(w,h)+8)*.9;
        int cols=(int)Math.Ceiling(Math.Sqrt(split?(double)count/MaxParts:count)),side=256;
        if(split) limit/=2; // 16 张半边长的 BC7 与一张 BGRA 占用相同
        while(side<limit && side/cols<need) side*=2;
        while(split && cols<MaxColumns && side/(cols+1)>=need) cols++; // 小图用不满时减少段数
        int cell=side/cols/4*4,pad=cell>=128?4:2;
        if(cell<16) throw new InvalidDataException(L.T("单帧过小，请提高图集上限或减少帧数。", "Frame cell too small. Increase the atlas limit or use fewer frames."));
        int inner=cell-2*pad;
        double scale=(double)inner/Math.Max(w,h);
        int dw=Math.Max(1,(int)Math.Round(w*scale)),dh=Math.Max(1,(int)Math.Round(h*scale));
        int per=split?cols*cols:count;
        var packed=split?new byte[(count+per-1)/per][]:null;
        byte[] atlas=[];
        int foot=0;
        using var sheet=new Bitmap(side,side,PixelFormat.Format32bppPArgb);
        using(var g=Graphics.FromImage(sheet)){
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode=PixelOffsetMode.Half;
            g.CompositingMode=CompositingMode.SourceCopy;
            for(int f=0,i=0;i<count;f++){
                ct.ThrowIfCancellationRequested();
                var img=frames.Next();
                if(f!=keep[i])continue;
                int at=i%per;
                var box=new Rectangle(at%cols*cell+(cell-dw)/2,at/cols*cell+(cell-dh)/2,dw,dh);
                g.DrawImage(img,box,0,0,w,h,GraphicsUnit.Pixel);
                i++;
                if(i%per==0 || i==count){
                    g.Flush(FlushIntention.Sync);
                    var pixels=Pixels(sheet);
                    if(brightness!=1) Dim(pixels,brightness);
                    for(int k=0;k<=at;k++) foot=Math.Max(foot,Lowest(pixels,side,new(k%cols*cell+(cell-dw)/2,k/cols*cell+(cell-dh)/2,dw,dh),foot));
                    if(packed==null) atlas=pixels;
                    else{
                        packed[(i-1)/per]=Pack(pixels,side,Levels(cell),ct);
                        g.Clear(Color.Transparent);
                    }
                }
                progress?.Report(i*100/count);
            }
        }
        return new(w,h,delays,side,cols,cell,pad,atlas,source,foot==0?1:(float)foot/dh,packed);
    }

    // 按显示亮度缩放颜色。像素是预乘的，颜色不能超过透明度。
    static void Dim(byte[] pixels,double brightness)
    {
        for(int i=0;i<pixels.Length;i+=4)
        for(int c=0;c<3;c++) pixels[i+c]=(byte)Math.Min(pixels[i+3],Math.Round(pixels[i+c]*brightness));
    }

    // 从下往上找第一行可见像素，只需查到已知最低处为止
    static int Lowest(byte[] pixels,int side,Rectangle box,int known)
    {
        for(int y=box.Height;y>known;y--)
        for(int x=0;x<box.Width;x++)
            if(pixels[((box.Y+y-1)*side+box.X+x)*4+3]>16) return y;
        return known;
    }

    static byte[] Pixels(Bitmap sheet)
    {
        int side=sheet.Width;
        var bits=sheet.LockBits(new Rectangle(0,0,side,side),ImageLockMode.ReadOnly,PixelFormat.Format32bppPArgb);
        try{
            var pixels=new byte[side*side*4];
            Marshal.Copy(bits.Scan0,pixels,0,pixels.Length);
            return pixels;
        } finally{sheet.UnlockBits(bits);}
    }

    /// 帧数超限时按时间均匀抽帧，总时长不变。
    public static (int[] Keep,int[] Delays) Thin(int[] delays,int max)
    {
        if(delays.Length<=max)return (Enumerable.Range(0,delays.Length).ToArray(),delays);
        long total=delays.Sum(d=>(long)d),start=0;
        var keep=new List<int>();var at=new List<long>();
        for(int i=0,slot=-1;i<delays.Length;start+=delays[i++]){
            int s=(int)(start*max/total);
            if(s==slot)continue;
            slot=s;keep.Add(i);at.Add(start);
        }
        at.Add(total);
        return (keep.ToArray(),keep.Select((_,i)=>checked((int)(at[i+1]-at[i]))).ToArray());
    }

    static byte[] Straight(byte[] pixels,int n)
    {
        var straight=new byte[n*n*4];
        for(int i=0;i<straight.Length;i+=4){
            int a=straight[i+3]=pixels[i+3];
            if(a!=0) for(int c=0;c<3;c++) straight[i+c]=(byte)Math.Min(255,(pixels[i+c]*255+a/2)/a);
        }
        return straight;
    }

    static int Levels(int cell)=>Math.Clamp((int)Math.Log2(cell)-2,1,7);

    static byte[] Pack(byte[] pixels,int side,int levels,CancellationToken ct)
    {
        using var ms=new MemoryStream(side*side*4/3+64);
        for(int l=0;l<levels;l++){
            ms.Write(Bc7.Encode(Straight(pixels,side>>l),side>>l,ct));
            if(l+1<levels) Halve(pixels,side>>l);
        }
        return ms.ToArray();
    }

    // Average premultiplied pixels so transparent borders do not darken.
    static void Halve(byte[] pixels,int n)
    {
        for(int y=0;y<n;y+=2)
        for(int x=0;x<n;x+=2)
        for(int c=0;c<4;c++){
            int p=(y*n+x)*4+c,q=p+n*4;
            pixels[y*n+x*2+c]=(byte)((pixels[p]+pixels[p+4]+pixels[q]+pixels[q+4]+2)/4);
        }
    }

    /// 第 part 张图集的最大一级，供窗口预览：单张为非预乘 BGRA，多张为 BC7
    public ReadOnlyMemory<byte> Preview(int part)=>Packed==null?Straight(Atlas,Side):Packed[part].AsMemory(0,Side*Side);

    public void WriteTexture(Stream output,int part)
    {
        int levels=Levels(Cell);
        using var bw=new BinaryWriter(output,System.Text.Encoding.UTF8,true);
        bw.Write(0x00800000);bw.Write(Packed==null?0x1450:0x6432);
        bw.Write((ushort)Side);bw.Write((ushort)Side);bw.Write((ushort)1);bw.Write((ushort)levels);
        bw.Write(0);bw.Write(Math.Min(1,levels-1));bw.Write(Math.Min(2,levels-1));
        int offset=80;
        for(int l=0;l<13;l++){
            bw.Write(l<levels?offset:0);
            offset+=(Packed==null?4:1)*(Side>>l)*(Side>>l);
        }
        if(Packed!=null){bw.Write(Packed[part]);return;}
        var pixels=(byte[])Atlas.Clone();
        for(int l=0;l<levels;l++){
            int n=Side>>l;
            bw.Write(Straight(pixels,n));
            if(l+1==levels) break;
            Halve(pixels,n);
        }
    }
}
