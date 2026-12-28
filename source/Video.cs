using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Threading;

partial class Link {
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint period);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd,IntPtr dc);
    [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr dc,int mode);
    [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr dst,int x,int y,int w,int h,
        IntPtr src,int sx,int sy,int sw,int sh,uint rop);
    static bool Windows {get{return Environment.OSVersion.Platform==PlatformID.Win32NT;}}

    // Scale directly into the reusable JPEG surface instead of allocating two images per frame.
    static void CaptureScaled(Graphics canvas,Rectangle screen,int w,int h) {
        bool copied=false;
        if(Windows) {
            IntPtr src=GetDC(IntPtr.Zero);
            if(src!=IntPtr.Zero) {
                try {
                    var dest=canvas.GetHdc();
                    try {
                        SetStretchBltMode(dest,4);
                        copied=StretchBlt(dest,0,0,w,h,src,screen.X,screen.Y,screen.Width,screen.Height,0x00CC0020);
                    } finally {canvas.ReleaseHdc(dest);}
                } finally {ReleaseDC(IntPtr.Zero,src);}
            }
        }
        if(!copied) {
            using(var src=new Bitmap(screen.Width,screen.Height))
            using(var g=Graphics.FromImage(src)) {
                g.CopyFromScreen(screen.Location,Point.Empty,screen.Size);
                canvas.DrawImage(src,0,0,w,h);
            }
        }
    }
    static void DrawPointer(Graphics canvas,Rectangle screen,int w,int h) {
        Point p=Cursor.Position;
        if(screen.Contains(p))canvas.FillEllipse(Brushes.OrangeRed,(p.X-screen.X)*w/screen.Width-3,(p.Y-screen.Y)*h/screen.Height-3,7,7);
    }

    // Advance on a 60 Hz clock, without catching up missed slots in bursts.
    internal static long Advance(long due,long now,long period) {
        return (now-due>period/4?now:due)+period;
    }
    void Video(Rectangle r) {
        var codec=ImageCodecInfo.GetImageEncoders().First(c=>c.MimeType=="image/jpeg");
        long period=Stopwatch.Frequency/60;
        bool hardwareFailed=false;
        using(var buf=new MemoryStream(256*1024))
        using(var opts=new EncoderParameters(1)) {
            opts.Param[0]=new EncoderParameter(Encoder.Quality,78L);
            while(!endingVideo) {
                if(!active){next.WaitOne(500);continue;}
                int w=Math.Min(width,r.Width),h=Math.Max(1,(w*r.Height+r.Width/2)/r.Width);
                long due=Stopwatch.GetTimestamp();
                IntPtr capture=IntPtr.Zero;
                bool precise=Windows && timeBeginPeriod(1)==0;
                try {
                    if(requestGpu && !hardwareFailed && GpuVideo.Available && ValidSize(w&~1,h&~1)) {
                        if(TryHardware(r,w&~1,h&~1,1))continue;
                        if(requestGpu && TryHardware(r,w&~1,h&~1,2))continue;
                        hardwareFailed=true;
                    }
                    if((requestTurbo||requestGpu) && TurboVideo(r,w,h,period))continue;
                    if(requestGpu && GpuVideo.Available && ValidSize(w,h))capture=GpuVideo.Open(3,w,h);
                    Mode(capture==IntPtr.Zero?"JPEG":"DXGI · JPEG");
                    using(var dst=new Bitmap(w,h,PixelFormat.Format32bppRgb))
                    using(var canvas=Graphics.FromImage(dst)) {
                        while(active && !endingVideo && w==Math.Min(width,r.Width)) {
                            if(Volatile.Read(ref pending)>=(extended?2:1)) {
                                next.WaitOne(100);continue;
                            }
                            long now=Stopwatch.GetTimestamp();
                            long wait=(due-now)*1000/Stopwatch.Frequency;
                            if(wait>0){next.WaitOne((int)wait);continue;}
                            due=Advance(due,now,period);
                            if(capture!=IntPtr.Zero && !CaptureGpu(capture,dst)){
                                GpuVideo.Close(capture);capture=IntPtr.Zero;Mode("JPEG");
                            }
                            if(capture==IntPtr.Zero)CaptureScaled(canvas,r,w,h);
                            DrawPointer(canvas,r,w,h);
                            buf.SetLength(0);
                            dst.Save(buf,codec,opts);
                            if(!active||endingVideo)break;
                            lock(write) {
                                Interlocked.Increment(ref pending);
                                write.Write((int)buf.Length);
                                write.Write(buf.GetBuffer(),0,(int)buf.Length);
                            }
                        }
                    }
                } finally {if(capture!=IntPtr.Zero)GpuVideo.Close(capture);if(precise)timeEndPeriod(1);}
            }
        }
    }

    sealed class Frame : IDisposable {
        // JPEG payloads often exceed the large-object-heap threshold.
        // Reuse a small number of buffers until GDI+ releases the backing stream.
        static readonly Stack<byte[]> pool=new Stack<byte[]>();
        static readonly Stack<Bitmap> bitmaps=new Stack<Bitmap>();
        internal static Bitmap Rent(int w,int h){
            lock(bitmaps)while(bitmaps.Count>0){
                var b=bitmaps.Pop();if(b.Width==w&&b.Height==h)return b;
                b.Dispose();
            }
            return new Bitmap(w,h,PixelFormat.Format32bppRgb);
        }
        internal static void Return(Bitmap b){
            lock(bitmaps){if(bitmaps.Count<3)bitmaps.Push(b);else b.Dispose();}
        }
        internal Frame(Bitmap b){Image=b;}
        readonly MemoryStream stream;
        readonly byte[] data;
        internal Image Image;
        public Frame(BinaryReader reader,int length) {
            lock(pool) {
                while(pool.Count>0) {
                    var candidate=pool.Pop();
                    if(candidate.Length>=length){data=candidate;break;}
                }
            }
            if(data==null)data=new byte[((length+65535)/65536)*65536];
            int pos=0;
            while(pos<length){
                int got=reader.Read(data,pos,length-pos);
                if(got==0)throw new EndOfStreamException();
                pos+=got;
            }
            stream=new MemoryStream(data,0,length,false);
        }
        internal Frame WithTurbo(FastJpeg decoder) {
            int w,h,n=(int)stream.Length;
            if(!decoder.Size(data,n,out w,out h))return null;
            var bitmap=Rent(w,h);
            if(decoder.Decode(data,n,bitmap))return new Frame(bitmap);
            Return(bitmap);return null;
        }
        internal void Decode(){
            Image=System.Drawing.Image.FromStream(stream,false,true);
        }
        public void Dispose(){
            if(stream==null){Return((Bitmap)Image);return;}
            if(Image!=null)Image.Dispose();
            stream.Dispose();
            lock(pool)if(pool.Count<4 && data.Length<=2097152)pool.Push(data);
        }
    }
    readonly object frameLock=new object();
    Frame waiting,shown;
    bool scheduled;
    int generation;
    void QueueFrame(Frame frame,int gen) {
        lock(frameLock) {
            if(gen!=generation||!active||closing){frame.Dispose();return;}
            if(waiting!=null)waiting.Dispose();
            waiting=frame;
            if(scheduled)return;
            scheduled=true;
        }
        BeginInvoke(new Action(Present));
    }
    void Present() {
        Frame fresh;
        lock(frameLock){fresh=waiting;waiting=null;scheduled=false;}
        if(fresh==null)return;
        if(!active||view==null){fresh.Dispose();return;}
        var old=shown;shown=fresh;picture.Image=shown.Image;
        if(old!=null)old.Dispose();
    }
    void ClearFrames() {
        lock(frameLock) {
            generation++;
            if(waiting!=null)waiting.Dispose();
            waiting=null;
        }
        picture.Image=null;
        if(shown!=null)shown.Dispose();
        shown=null;
    }
}
