using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Kinesis;

// Decoder for pack.py's single raw LZMA2 stream only. 32 MiB history,
// lc=3, lp=0, pb=2, no external dictionaries or archive filenames.
// The caller authenticates the embedded bytes and bounds the output.
internal sealed class Lzma2Reader
{
    private const int Window=1<<25, Mask=Window-1;
    private readonly byte[] history=new byte[Window],chunk=new byte[65536];
    private int pos,next,limit,state;
    private int a,b,c,d;
    private uint range,code;
    private readonly ushort[] match=new ushort[48],repeat=new ushort[12],shortRep=new ushort[48],
        group0=new ushort[12],group1=new ushort[12],group2=new ushort[12],
        literal=new ushort[768*8],length=new ushort[322],repLength=new ushort[322],
        slots=new ushort[4*64],distances=new ushort[114],align=new ushort[16];

    private void Reset()
    {
        state=0;a=b=c=d=1;
        foreach(var model in new[]{match,repeat,shortRep,group0,group1,group2,literal,length,repLength,slots,distances,align})
            Array.Fill<ushort>(model,1024);
    }
    private static InvalidDataException Invalid()=>new("Invalid Kinesis LZMA2 stream");
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Normalize()
    {
        if(range>=0x1000000)return;
        if(next>=limit)throw Invalid();
        range<<=8;
        code=code<<8|chunk[next++];
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Bit(ushort[] probs,int i)
    {
        uint p=probs[i],cut=(range>>11)*p;
        int value;
        if(code<cut)
        {
            range=cut;probs[i]=(ushort)(p+((2048-p)>>5));value=0;
        }
        else
        {
            code-=cut;range-=cut;probs[i]=(ushort)(p-(p>>5));value=1;
        }
        Normalize();return value;
    }
    private int Tree(ushort[] model,int start,int width)
    {
        int node=1;
        for(int i=0;i<width;i++)node=node*2+Bit(model,start+node);
        return node-(1<<width);
    }
    private int Reversed(ushort[] model,int start,int width)
    {
        int node=1,value=0;
        for(int i=0;i<width;i++)
        {
            int digit=Bit(model,start+node);
            node=node*2+digit;value|=digit<<i;
        }
        return value;
    }
    private int Length(ushort[] model,int context)
    {
        if(Bit(model,0)==0)return 2+Tree(model,2+8*context,3);
        if(Bit(model,1)==0)return 10+Tree(model,34+8*context,3);
        return 18+Tree(model,66,8);
    }
    private int Distance(int count)
    {
        int slot=Tree(slots,Math.Min(3,count-2)*64,6);
        if(slot<4)return slot+1;
        if(slot>=50)throw Invalid();
        int bits=(slot>>1)-1,baseDist=(2+(slot&1))<<bits;
        if(slot<14)return 1+baseDist+Reversed(distances,baseDist-slot-1,bits);
        int value=0;
        for(int i=bits;i>4;i--)
        {
            range>>=1;value<<=1;
            if(code>=range){code-=range;value++;}
            Normalize();
        }
        return 1+baseDist+(value<<4)+Reversed(align,0,4);
    }
    private void Literal()
    {
        int prev=pos==0?0:history[(pos-1)&Mask];
        int start=(prev>>5)*768,node=1;
        if(state>=7)
        {
            int hint=history[(pos-a)&Mask];
            do
            {
                int predict=(hint>>7)&1;hint<<=1;
                int bit=Bit(literal,start+256+(predict<<8)+node);
                node=2*node+bit;
                if(bit!=predict)break;
            }while(node<256);
        }
        while(node<256)node=node*2+Bit(literal,start+node);
        history[pos++&Mask]=(byte)node;
        state=state<4?0:state<10?state-3:state-6;
    }
    private void Decode(int end)
    {
        if(limit<5 || chunk[0]!=0)throw Invalid();
        range=uint.MaxValue;code=BinaryPrimitives.ReadUInt32BigEndian(chunk.AsSpan(1));next=5;
        while(pos<end)
        {
            int context=pos&3,index=4*state+context;
            if(Bit(match,index)==0){Literal();continue;}
            int n;
            if(Bit(repeat,state)==0)
            {
                n=Length(length,context);
                d=c;c=b;b=a;a=Distance(n);
                state=state<7?7:10;
            }
            else
            {
                if(Bit(group0,state)==0)
                {
                    if(Bit(shortRep,index)==0)
                    {
                        if(a>pos)throw Invalid();
                        state=state<7?9:11;
                        history[pos&Mask]=history[(pos-a)&Mask];pos++;continue;
                    }
                }
                else
                {
                    int off;
                    if(Bit(group1,state)==0)off=b;
                    else
                    {
                        if(Bit(group2,state)==0)off=c;
                        else{off=d;d=c;}
                        c=b;
                    }
                    b=a;a=off;
                }
                n=Length(repLength,context);state=state<7?8:11;
            }
            if(a>pos || n>end-pos)throw Invalid();
            for(int i=0;i<n;i++,pos++)history[pos&Mask]=history[(pos-a)&Mask];
        }
        if(next!=limit || code!=0)throw Invalid();
    }

    internal void Expand(Stream source,Stream dest,int size,CancellationToken token,Action<int> report)
    {
        int Byte(){int v=source.ReadByte();return v<0?throw Invalid():v;}
        int Size()=>1+(Byte()<<8)+Byte();
        bool needProperties=true,needReset=true;
        while(true)
        {
            token.ThrowIfCancellationRequested();
            int control=Byte();
            if(control==0)break;
            bool raw=control<128,reset=control==1 || control>=224;
            if(reset!=(pos==0) || raw && control>2)throw Invalid();
            int start=pos,n=Size()+(raw?0:(control&31)<<16);
            if(n>size-pos)throw Invalid();
            if(raw)
            {
                int left=Math.Min(n,Window-(pos&Mask));
                source.ReadExactly(history.AsSpan(pos&Mask,left));
                source.ReadExactly(history.AsSpan(0,n-left));
                pos+=n;needReset=true;
            }
            else
            {
                limit=Size();
                if(control>=192)
                {
                    if(Byte()!=0x5d)throw Invalid();
                    needProperties=false;
                }
                if(control>=160){Reset();needReset=false;}
                if(needProperties || needReset)throw Invalid();
                source.ReadExactly(chunk.AsSpan(0,limit));
                Decode(pos+n);
            }
            int first=Math.Min(n,Window-(start&Mask));
            dest.Write(history,start&Mask,first);
            if(first<n)dest.Write(history,0,n-first);
            report(pos);
        }
        if(pos!=size || source.ReadByte()!=-1)throw Invalid();
    }
}
