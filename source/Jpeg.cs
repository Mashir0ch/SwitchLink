using System;
using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Threading;

// x64 codec is self-contained and has no dependency on the Media Foundation DLLs.
internal sealed class FastJpeg : IDisposable {
    delegate IntPtr Create(int width,int height);
    delegate void Destroy(IntPtr session);
    delegate int FrameProc(IntPtr session,int x,int y,int sw,int sh,int cx,int cy,out IntPtr jpeg);
    delegate int Header(IntPtr session,byte[] data,int len,out int w,out int h);
    delegate int ReadProc(IntPtr session,byte[] data,int len,IntPtr pixels,int pitch,int w,int h);
    static Create create;
    static Destroy destroy;
    static FrameProc frame;
    static Header info;
    static ReadProc read;
    static readonly Lazy<bool> ready=new Lazy<bool>(Load);
    static bool Load(){
        try{
            var module=GpuVideo.Module("SwitchJpeg.dll");
            if(module==IntPtr.Zero)return false;
            create=GpuVideo.Export<Create>(module,"jpeg_begin");
            destroy=GpuVideo.Export<Destroy>(module,"jpeg_end");
            frame=GpuVideo.Export<FrameProc>(module,"jpeg_frame");
            info=GpuVideo.Export<Header>(module,"jpeg_info");
            read=GpuVideo.Export<ReadProc>(module,"jpeg_read");
            return true;
        }catch(Exception){return false;}
    }
    IntPtr session;
    FastJpeg(IntPtr instance){session=instance;}
    internal static FastJpeg Open(int w=0,int h=0) {
        if(!ready.Value)return null;
        var instance=create(w,h);
        return instance==IntPtr.Zero?null:new FastJpeg(instance);
    }
    internal int Grab(Rectangle r,Point p,ref byte[] packet) {
        IntPtr ptr;
        int n=frame(session,r.X,r.Y,r.Width,r.Height,p.X-r.X,p.Y-r.Y,out ptr);
        if(n<=0||n>8388608)return 0;
        if(packet==null||packet.Length<n+4)packet=new byte[((n+4+65535)/65536)*65536];
        packet[0]=(byte)n;packet[1]=(byte)(n>>8);packet[2]=(byte)(n>>16);packet[3]=(byte)(n>>24);
        Marshal.Copy(ptr,packet,4,n);
        return n+4;
    }
    internal bool Size(byte[] data,int n,out int w,out int h){return info(session,data,n,out w,out h)!=0;}
    internal bool Decode(byte[] data,int n,Bitmap b){
        var bits=b.LockBits(new Rectangle(0,0,b.Width,b.Height),ImageLockMode.WriteOnly,PixelFormat.Format32bppRgb);
        try{return read(session,data,n,bits.Scan0,bits.Stride,bits.Width,bits.Height)!=0;}
        finally{b.UnlockBits(bits);}
    }
    public void Dispose(){if(session!=IntPtr.Zero)destroy(session);session=IntPtr.Zero;}
}

partial class Link {
    const int TurboRequest=0x534C0501;
    volatile bool requestTurbo;
    FastJpeg fastDecoder;
    bool triedDecoder;
    byte[] jpegPacket;
    void CloseFastDecoder(){
        if(fastDecoder!=null)fastDecoder.Dispose();
        fastDecoder=null;triedDecoder=false;
    }
    Frame DecodeJpeg(Frame source) {
        if(profile!=Classic && !triedDecoder){
            triedDecoder=true;fastDecoder=FastJpeg.Open();
        }
        if(fastDecoder!=null){
            Frame decoded=source.WithTurbo(fastDecoder);
            if(decoded!=null){source.Dispose();return decoded;}
            fastDecoder.Dispose();fastDecoder=null;
        }
        source.Decode();return source;
    }
    static readonly byte[] receivedFrame={2,0,0,0,0,0,0,0,0,0,0,0};
    void AckFrame(){
        // Return a video credit directly on the receiver thread. Mouse bursts
        // should not add a queue wake-up between a complete frame and its ACK.
        lock(write)write.Write(receivedFrame);
    }
    bool TurboVideo(Rectangle screen,int w,int h,long period) {
        int epoch=Volatile.Read(ref streamEpoch);
        using(var compressor=FastJpeg.Open(w,h)){
            if(compressor==null)return false;
            long due=System.Diagnostics.Stopwatch.GetTimestamp();
            while(active&&!endingVideo && epoch==Volatile.Read(ref streamEpoch)) {
                if(Volatile.Read(ref pending)>=2){next.WaitOne(50);continue;}
                long now=System.Diagnostics.Stopwatch.GetTimestamp();
                long ms=(due-now)*1000/System.Diagnostics.Stopwatch.Frequency;
                if(ms>0){next.WaitOne((int)ms);continue;}
                due=Advance(due,now,period);
                int bytes=compressor.Grab(screen,Cursor.Position,ref jpegPacket);
                if(bytes<=0)return false;
                if(!active||endingVideo||epoch!=Volatile.Read(ref streamEpoch))break;
                Mode("TurboJPEG");
                lock(write){
                    Interlocked.Increment(ref pending);
                    write.Write(jpegPacket,0,bytes);
                }
            }
            return true;
        }
    }
}
