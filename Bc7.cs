namespace PowderGif;

/// BC7 编码，体积是 BGRA 的四分之一。默认用模式 6（每块一条 RGBA 渐变、16 级），
/// 透明度有变化的块再试模式 5（颜色与透明度各自 4 级），取误差小的。
static class Bc7
{
    static readonly int[] Weights=[0,4,9,13,17,21,26,30,34,38,43,47,51,55,60,64];

    /// 非预乘 BGRA，边长为 4 的倍数
    public static byte[] Encode(byte[] bgra,int side,CancellationToken ct=default)
    {
        int n=side/4;
        var output=new byte[n*n*16];
        // 留出核心给正在运行的游戏
        var options=new ParallelOptions{MaxDegreeOfParallelism=Math.Max(1,Environment.ProcessorCount/2),CancellationToken=ct};
        Parallel.For(0,n,options,y=>{
            Span<float> px=stackalloc float[64];
            for(int x=0;x<n;x++) Block(bgra,side,x*4,y*4,px,output.AsSpan((y*n+x)*16,16));
        });
        return output;
    }

    static void Block(byte[] src,int side,int x0,int y0,Span<float> px,Span<byte> dst)
    {
        Span<float> fill=stackalloc float[3];
        fill.Clear();
        int seen=0,solid=0;
        for(int i=0;i<16;i++){
            int p=((y0+i/4)*side+x0+i%4)*4;
            for(int c=0;c<4;c++) px[i*4+c]=src[p+c];
            if(src[p+3]==255) solid++;
            if(src[p+3]==0) continue;
            seen++;
            for(int c=0;c<3;c++) fill[c]+=src[p+c];
        }
        if(seen==0){dst.Clear();dst[0]=0x40;return;}
        // 全透明像素没有颜色，借用同块平均色，避免边缘发黑
        for(int i=0;i<16;i++) if(px[i*4+3]==0) for(int c=0;c<3;c++) px[i*4+c]=fill[c]/seen;
        Span<float> e0=stackalloc float[4],e1=stackalloc float[4];
        Line(px,4,false,e0,e1);

        Span<int> q=stackalloc int[8],best=stackalloc int[8],index=stackalloc int[16],chosen=stackalloc int[16];
        Span<float> ax=stackalloc float[4],bx=stackalloc float[4];
        float error=float.MaxValue;
        for(int pass=0;pass<2;pass++){
            Quantize(e0,q[..4],solid==16);Quantize(e1,q[4..],solid==16);
            float now=Fit(px,q,index);
            if(now<error){error=now;q.CopyTo(best);index.CopyTo(chosen);}
            if(pass==1 || now==0) break;
            // 固定索引，用最小二乘重算两端
            float aa=0,ab=0,bb=0;
            ax.Clear();bx.Clear();
            for(int i=0;i<16;i++){
                float b=Weights[index[i]]/64f,a=1-b;
                aa+=a*a;ab+=a*b;bb+=b*b;
                for(int c=0;c<4;c++){ax[c]+=a*px[i*4+c];bx[c]+=b*px[i*4+c];}
            }
            float det=aa*bb-ab*ab;
            if(Math.Abs(det)<1e-4f) break;
            for(int c=0;c<4;c++){e0[c]=(ax[c]*bb-bx[c]*ab)/det;e1[c]=(bx[c]*aa-ax[c]*ab)/det;}
        }
        if(solid<16 && Mode5(px,Error6(px,best,chosen),dst)) return;
        if(chosen[0]>=8){ // 首个索引只存 3 位
            for(int c=0;c<4;c++) (best[c],best[c+4])=(best[c+4],best[c]);
            for(int i=0;i<16;i++) chosen[i]=15-chosen[i];
        }
        UInt128 bits=0x40;int at=7;
        void Put(ref UInt128 b,int value,int count){b|=(UInt128)(uint)value<<at;at+=count;}
        foreach(int c in (ReadOnlySpan<int>)[2,1,0,3]){Put(ref bits,best[c]>>1,7);Put(ref bits,best[c+4]>>1,7);}
        Put(ref bits,best[0]&1,1);Put(ref bits,best[4]&1,1);
        for(int i=0;i<16;i++) Put(ref bits,chosen[i],i==0?3:4);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt128LittleEndian(dst,bits);
    }

    /// 沿主轴求渐变两端。weighted 时按透明度加权，看不见的像素不参与。
    static void Line(ReadOnlySpan<float> px,int dim,bool weighted,Span<float> e0,Span<float> e1)
    {
        Span<float> mean=stackalloc float[4],cov=stackalloc float[16],axis=stackalloc float[4],next=stackalloc float[4];
        mean.Clear();cov.Clear();axis.Clear();
        float sum=0;
        for(int i=0;i<16;i++){
            float w=weighted?px[i*4+3]:1;sum+=w;
            for(int c=0;c<dim;c++) mean[c]+=w*px[i*4+c];
        }
        for(int c=0;c<dim;c++) mean[c]/=sum;
        for(int i=0;i<16;i++){
            float w=(weighted?px[i*4+3]:1)/sum;
            for(int a=0;a<dim;a++) for(int b=0;b<dim;b++) cov[a*4+b]+=w*(px[i*4+a]-mean[a])*(px[i*4+b]-mean[b]);
        }
        int major=0;
        for(int c=1;c<dim;c++) if(cov[c*5]>cov[major*5]) major=c;
        for(int c=0;c<dim;c++) axis[c]=cov[major*4+c];
        float len=0;
        for(int k=0;k<7;k++){
            len=0;
            for(int a=0;a<dim;a++) len+=axis[a]*axis[a];
            if(len<1e-6f) break;
            len=1/MathF.Sqrt(len);
            for(int a=0;a<dim;a++) axis[a]*=len;
            if(k==6) break;
            for(int a=0;a<dim;a++){next[a]=0;for(int b=0;b<dim;b++) next[a]+=cov[a*4+b]*axis[b];}
            next[..dim].CopyTo(axis);
        }
        float lo=0,hi=0;
        if(len>=1e-6f){
            lo=float.MaxValue;hi=float.MinValue;
            for(int i=0;i<16;i++){
                if(weighted && px[i*4+3]==0) continue;
                float t=0;
                for(int c=0;c<dim;c++) t+=(px[i*4+c]-mean[c])*axis[c];
                lo=Math.Min(lo,t);hi=Math.Max(hi,t);
            }
        }
        for(int c=0;c<dim;c++){e0[c]=mean[c]+lo*axis[c];e1[c]=mean[c]+hi*axis[c];}
    }

    // 两种模式的比较标准：颜色误差按可见程度折算，透明度误差加倍
    static float Visible(ReadOnlySpan<float> px,int i,float b,float g,float r,float a)
    {
        float see=px[i*4+3]/255,db=b-px[i*4],dg=g-px[i*4+1],dr=r-px[i*4+2],da=a-px[i*4+3];
        return (db*db+dg*dg+dr*dr)*see*see+da*da*2;
    }
    static float Error6(ReadOnlySpan<float> px,ReadOnlySpan<int> q,ReadOnlySpan<int> index)
    {
        float total=0;
        for(int i=0;i<16;i++){
            int w=Weights[index[i]];
            total+=Visible(px,i,Mix(q[0],q[4],w),Mix(q[1],q[5],w),Mix(q[2],q[6],w),Mix(q[3],q[7],w));
        }
        return total;
    }
    static int Mix(int a,int b,int w)=>(a*(64-w)+b*w+32)/64;

    static readonly int[] Coarse=[0,21,43,64];

    /// 误差小于 limit 时写入 dst 并返回 true
    static bool Mode5(ReadOnlySpan<float> px,float limit,Span<byte> dst)
    {
        Span<float> e0=stackalloc float[4],e1=stackalloc float[4];
        Line(px,3,true,e0,e1);
        Span<int> q=stackalloc int[6],v=stackalloc int[6],color=stackalloc int[16],alpha=stackalloc int[16];
        for(int c=0;c<3;c++){
            q[c]=Math.Clamp((int)MathF.Round(e0[c]*127/255),0,127);q[c+3]=Math.Clamp((int)MathF.Round(e1[c]*127/255),0,127);
            v[c]=q[c]<<1|q[c]>>6;v[c+3]=q[c+3]<<1|q[c+3]>>6;
        }
        int a0=255,a1=0;
        for(int i=0;i<16;i++){a0=Math.Min(a0,(int)px[i*4+3]);a1=Math.Max(a1,(int)px[i*4+3]);}
        float total=0;
        for(int i=0;i<16;i++){
            float bestColor=float.MaxValue,bestAlpha=float.MaxValue;
            for(int k=0;k<4;k++){
                int w=Coarse[k];float err=0;
                for(int c=0;c<3;c++){float d=Mix(v[c],v[c+3],w)-px[i*4+c];err+=d*d;}
                if(err<bestColor){bestColor=err;color[i]=k;}
                err=Math.Abs(Mix(a0,a1,w)-px[i*4+3]);
                if(err<bestAlpha){bestAlpha=err;alpha[i]=k;}
            }
            int cw=Coarse[color[i]];
            total+=Visible(px,i,Mix(v[0],v[3],cw),Mix(v[1],v[4],cw),Mix(v[2],v[5],cw),Mix(a0,a1,Coarse[alpha[i]]));
        }
        if(total>=limit) return false;
        if(color[0]>=2){ // 首个索引只存 1 位
            for(int c=0;c<3;c++) (q[c],q[c+3])=(q[c+3],q[c]);
            for(int i=0;i<16;i++) color[i]=3-color[i];
        }
        if(alpha[0]>=2){
            (a0,a1)=(a1,a0);
            for(int i=0;i<16;i++) alpha[i]=3-alpha[i];
        }
        UInt128 bits=0x20;int at=8; // 模式 5，不旋转通道
        void Put(ref UInt128 b,int value,int count){b|=(UInt128)(uint)value<<at;at+=count;}
        for(int c=2;c>=0;c--){Put(ref bits,q[c],7);Put(ref bits,q[c+3],7);}
        Put(ref bits,a0,8);Put(ref bits,a1,8);
        for(int i=0;i<16;i++) Put(ref bits,color[i],i==0?1:2);
        for(int i=0;i<16;i++) Put(ref bits,alpha[i],i==0?1:2);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt128LittleEndian(dst,bits);
        return true;
    }

    // 每端四个通道共用最低位，取误差小的那个；整块不透明时必须为 1，否则到不了 255
    static void Quantize(ReadOnlySpan<float> e,Span<int> q,bool opaque)
    {
        float best=float.MaxValue;
        Span<int> v=stackalloc int[4];
        for(int p=opaque?1:0;p<2;p++){
            float err=0;
            for(int c=0;c<4;c++){
                float x=Math.Clamp(e[c],0,255);
                v[c]=Math.Clamp((int)MathF.Round((x-p)/2),0,127)*2+p;
                err+=(v[c]-x)*(v[c]-x)*(c==3?4:1);
            }
            if(err<best){best=err;v.CopyTo(q);}
        }
    }

    static float Fit(ReadOnlySpan<float> px,ReadOnlySpan<int> q,Span<int> index)
    {
        Span<float> d=stackalloc float[4];
        float len=0,total=0;
        for(int c=0;c<4;c++){d[c]=q[c+4]-q[c];len+=d[c]*d[c];}
        for(int i=0;i<16;i++){
            float t=0;
            if(len>0){for(int c=0;c<4;c++) t+=(px[i*4+c]-q[c])*d[c];t/=len;}
            int k=Math.Clamp((int)MathF.Round(t*15),0,15);
            index[i]=k;
            for(int c=0;c<4;c++){
                float x=(q[c]*(64-Weights[k])+q[c+4]*Weights[k]+32)/64-px[i*4+c];
                total+=x*x;
            }
        }
        return total;
    }
}
