using System.Text;
using NAudio.Wave;
namespace PowderGif;

record GearSound(byte[] Bytes,double Seconds)
{
    public static byte[] Resource(string name){
        using var stream=typeof(GearSound).Assembly.GetManifestResourceStream("PowderGif."+name)??throw new InvalidDataException(name);
        using var data=new MemoryStream();stream.CopyTo(data);return data.ToArray();
    }
    public static GearSound Load(string file, float volume, CancellationToken token = default)
    {
        using var input = AudioSource.Open(file);
        input.Gain.Volume = Math.Clamp(volume, 0, 1);
        return Encode(input.Pcm, token);
    }
    static GearSound Wrap(int format,int channels,int rate,double seconds,byte[] header,byte[] audio){
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        w.Write(Resource("sound.bin"));
        w.Write(audio.Length);w.Write(channels);w.Write(rate);w.Write(format);
        w.Write(0L);w.Write(header.Length);w.Write(0x01000000);
        w.Write(header);w.Write(audio);
        while(ms.Length%16!=0)w.Write((byte)0);
        ms.Position=16;w.Write((int)ms.Length);
        foreach(int pos in new[]{308,416}){ms.Position=pos;w.Write((int)Math.Ceiling(seconds*1000)+5);}
        return new(ms.ToArray(),seconds);
    }
    // Microsoft ADPCM stereo blocks, 7 predictor pairs and one nibble per channel.
    static readonly int[] A=[256,512,0,192,240,460,392],B=[0,-256,0,64,0,-208,-232];
    static readonly int[] Adapt=[230,230,230,230,307,409,512,614,768,614,512,409,307,230,230,230];
    static GearSound Encode(IWaveProvider pcm, CancellationToken token){
        const int align=1024,samples=align-12;
        using var fmt=new MemoryStream();
        using var w=new BinaryWriter(fmt);
        w.Write((short)2);w.Write((short)2);w.Write(48000);w.Write(48000*align/samples);
        w.Write((short)align);w.Write((short)4);w.Write((short)32);w.Write((short)samples);w.Write((short)7);
        for(int i=0;i<7;i++){w.Write((short)A[i]);w.Write((short)B[i]);}
        using var output=new MemoryStream();
        using var writer=new BinaryWriter(output);
        var raw=new byte[samples*4];
        var pred=new int[2];var delta=new int[2];var one=new int[2];var two=new int[2];
        int S(int i,int c)=>BitConverter.ToInt16(raw,4*i+2*c);
        while(true){
            token.ThrowIfCancellationRequested();
            int n=0,read;
            while(n<raw.Length && (read=pcm.Read(raw,n,raw.Length-n))>0)n+=read;
            if(n==0)break;
            Array.Clear(raw,n,raw.Length-n);
            for(int c=0;c<2;c++){
                long best=long.MaxValue;
                for(int k=0;k<7;k++){
                    long err=0;
                    for(int i=2;i<48;i++)err+=Math.Abs(S(i,c)-(A[k]*S(i-1,c)+B[k]*S(i-2,c))/256);
                    if(err<best){best=err;pred[c]=k;}
                }
                one[c]=S(1,c);two[c]=S(0,c);
                delta[c]=Math.Clamp((int)(best/46),16,32767);
                writer.Write((byte)pred[c]);
            }
            foreach(var pair in new[]{delta,one,two})foreach(int v in pair)writer.Write((short)v);
            for(int i=2;i<samples;i++){
                int packed=0;
                for(int c=0;c<2;c++){
                    int k=pred[c],f=(A[k]*one[c]+B[k]*two[c])/256;
                    int q=Math.Clamp((int)Math.Round((S(i,c)-f)/(double)delta[c]),-8,7);
                    two[c]=one[c];one[c]=Math.Clamp(f+q*delta[c],-32768,32767);
                    delta[c]=(int)Math.Clamp((long)delta[c]*Adapt[q&15]/256,16,32767);
                    packed=(packed<<4)|(q&15);
                }
                writer.Write((byte)packed);
            }
            if(output.Length>52000000)throw new InvalidDataException(L.T("音频过长，请先剪辑。", "Audio too long. Trim it first."));
        }
        if(output.Length==0)throw new InvalidDataException(L.T("没有读到音频数据。", "No audio samples found."));
        return Wrap(12,2,48000,output.Length/align*samples/48000d,fmt.ToArray(),output.ToArray());
    }
    // Only copy the sound emitter. The image template supplies the binding and timeline.
    public static byte[] Emitter(string sound, int ticks)
    {
        byte[]? emitter = null;
        Package.Edit(Resource("audio.avfx"), ("AVFX", root => Package.Edit(root, ("Emit", v => emitter = v))));
        var body = Package.Edit(emitter!, ("SdNo", _ => BitConverter.GetBytes(0)),
            ("Life", a => Package.Edit(a, ("Val", _ => BitConverter.GetBytes((float)ticks)))));
        var path = Encoding.ASCII.GetBytes(sound + "\0");
        using var m = new MemoryStream();
        using var w = new BinaryWriter(m);
        w.Write("mNdS"u8);
        w.Write(path.Length);
        w.Write(path);
        w.Write(new byte[(-path.Length) & 3]);
        w.Write(body);
        return m.ToArray();
    }
}
