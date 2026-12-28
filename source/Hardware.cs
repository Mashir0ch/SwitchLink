using System;
using System.IO;
using System.Threading;
using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Windows.Forms;
using System.Security.Cryptography;
using System.Runtime.InteropServices;


// Only load the embedded build, by full path, with dependencies restricted to System32.
internal static class GpuVideo {
    [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr LoadLibraryEx(string path,IntPtr file,int flags);
    [DllImport("kernel32",ExactSpelling=true,CharSet=CharSet.Ansi)]
    static extern IntPtr GetProcAddress(IntPtr library,string function);
    internal delegate IntPtr OpenProc(int mode,int w,int h);
    internal delegate void CloseProc(IntPtr codec);
    internal delegate int EncodeProc(IntPtr codec,[Out] byte[] payload,int capacity);
    internal delegate int CaptureProc(IntPtr codec,IntPtr pixels,int stride);
    internal static CaptureProc Capture;
    internal delegate int DecodeProc(IntPtr codec,byte[] payload,int n,IntPtr pixels,int stride);
    internal static OpenProc Open;
    internal static CloseProc Close;
    internal static EncodeProc Encode;
    internal static DecodeProc Decode;
    static readonly Lazy<bool> ready=new Lazy<bool>(Load);
    internal static bool Available {get{return ready.Value;}}
    static T Export<T>(IntPtr dll,string name) where T:class {
        return Marshal.GetDelegateForFunctionPointer(GetProcAddress(dll,name),typeof(T)) as T;
    }
    static bool Load(){
        if(Environment.OSVersion.Platform!=PlatformID.Win32NT||IntPtr.Size!=8)return false;
        try {
            using(var src=Assembly.GetExecutingAssembly().GetManifestResourceStream("SwitchVideo.dll"))
            using(var hash=SHA256.Create()){
                if(src==null)return false;
                string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SwitchLink","video");
                Directory.CreateDirectory(dir);
                string id=BitConverter.ToString(hash.ComputeHash(src)).Replace("-","");
                string path=Path.Combine(dir,id+".dll");
                if(!File.Exists(path)){
                    string tmp=path+".tmp-"+Guid.NewGuid().ToString("N");
                    src.Position=0;
                    using(var file=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))src.CopyTo(file);
                    File.Move(tmp,path);
                }
                using(var file=File.OpenRead(path)){
                    if(BitConverter.ToString(hash.ComputeHash(file)).Replace("-","")!=id)return false;
                    var module=LoadLibraryEx(path,IntPtr.Zero,0x800);
                    if(module==IntPtr.Zero)return false;
                    Open=Export<OpenProc>(module,"sl_open");Close=Export<CloseProc>(module,"sl_close");
                    Capture=Export<CaptureProc>(module,"sl_capture");
                    Encode=Export<EncodeProc>(module,"sl_encode");Decode=Export<DecodeProc>(module,"sl_decode");
                    return true;
                }
            }
        } catch(Exception){return false;}
    }
}

partial class Link {
    const int H264Request=0x534C0401, H264Packet=int.MinValue+1, MaxVideo=4194304;
    volatile bool requestGpu,decoderFailed;
    bool useGpu;
    readonly CheckBox accelerate=new CheckBox();
    string modeLabel="";
    static string DisableGpu {get{return Path.Combine(folder,"no-gpu");}}
    void SetupVideoOptions(){
        accelerate.Bounds=Box(0,255,470,40);accelerate.Font=Face(14);
        accelerate.Text="Аппаратное видео H.264, если доступно";
        accelerate.Checked=!File.Exists(DisableGpu);
        accelerate.CheckedChanged+=(s,e)=>{
            try{
                Directory.CreateDirectory(folder);
                if(accelerate.Checked)File.Delete(DisableGpu);else File.WriteAllText(DisableGpu,"off");
            }catch{updateHelp.Text="Настройка видео изменена до закрытия приложения.";}
        };
        prefs.Controls.Add(accelerate);
    }
    void Mode(string value){
        if(closing || modeLabel==value)return;
        modeLabel=value;
        BeginInvoke(new Action(()=>{
            if(!connected)return;
            Text="SwitchLink   ·   "+value;
            if(windowed && view!=null)view.Text="SwitchLink   ·   "+value+"   ·   F3  Монитор     F4  Во весь экран";
            Invalidate();
        }));
    }
    void StartStream() {
        Send(1,width,useGpu && !decoderFailed && GpuVideo.Available?H264Request:0);
    }
    int codecSequence,streamEpoch;
    bool CaptureGpu(IntPtr capture,Bitmap bitmap){
        var bits=bitmap.LockBits(new Rectangle(0,0,bitmap.Width,bitmap.Height),ImageLockMode.WriteOnly,PixelFormat.Format32bppRgb);
        try{return GpuVideo.Capture(capture,bits.Scan0,bits.Stride)>0;}
        finally{bitmap.UnlockBits(bits);}
    }
    bool TryHardware(Rectangle screen,int w,int h,int mode) {
        int epoch=Volatile.Read(ref streamEpoch);
        IntPtr enc=GpuVideo.Open(mode,w,h);
        if(enc==IntPtr.Zero)return false;
        int sequence=++codecSequence;
        try {
            byte[] data=new byte[MaxVideo];
            int stalls=0;
            long period=System.Diagnostics.Stopwatch.Frequency/60;
            long due=System.Diagnostics.Stopwatch.GetTimestamp();
            while(active && requestGpu && !endingVideo && epoch==Volatile.Read(ref streamEpoch)) {
                if(Volatile.Read(ref pending)>=2){next.WaitOne(50);continue;}
                long now=System.Diagnostics.Stopwatch.GetTimestamp();
                long ms=(due-now)*1000/System.Diagnostics.Stopwatch.Frequency;
                if(ms>0){next.WaitOne((int)ms);continue;}
                due=Advance(due,now,period);
                int n=GpuVideo.Encode(enc,data,data.Length);
                if(n<0||n>data.Length)return false;
                if(n==0){if(++stalls>=10)return false;continue;}
                stalls=0;
                if(!active||!requestGpu||endingVideo||epoch!=Volatile.Read(ref streamEpoch))break;
                Mode("H.264 · GPU");
                Point cursor=Cursor.Position;
                byte[] header=VideoHeader(n,w,h,sequence,(cursor.X-screen.X)*w/screen.Width,(cursor.Y-screen.Y)*h/screen.Height);
                lock(write){
                    Interlocked.Increment(ref pending);
                    write.Write(header);write.Write(data,0,n);
                }
            }
            return true;
        } finally {GpuVideo.Close(enc);}
    }
    internal static byte[] VideoHeader(int n,int w,int h,int sequence,int x,int y) {
        int[] fields={H264Packet,n,w,h,sequence,x,y};
        var bytes=new byte[28];Buffer.BlockCopy(fields,0,bytes,0,28);return bytes;
    }
    internal static bool ValidSize(int w,int h){
        return w>=64&&w<=1920&&h>=64&&h<=2160&&(w&1)==0&&(h&1)==0;
    }
    IntPtr decoder;
    int decoderSequence,decoderWidth,decoderHeight;
    byte[] compressed;
    void CloseDecoder(){
        if(decoder!=IntPtr.Zero){GpuVideo.Close(decoder);decoder=IntPtr.Zero;}
    }
    void ReceiveHardware(){
        int n=read.ReadInt32(),w=read.ReadInt32(),h=read.ReadInt32(),id=read.ReadInt32();
        int x=read.ReadInt32(),y=read.ReadInt32();
        if(n<=0||n>MaxVideo||!ValidSize(w,h))throw new InvalidDataException("Ошибка формата видео");
        int gen=Volatile.Read(ref generation);
        if(compressed==null||compressed.Length<n)compressed=new byte[((n+65535)/65536)*65536];
        int pos=0;
        while(pos<n){
            int count=read.Read(compressed,pos,n-pos);
            if(count<=0)throw new EndOfStreamException();
            pos+=count;
        }
        Send(2);
        if(!active || decoderFailed || gen!=Volatile.Read(ref generation))return;
        Bitmap image=null;
        try{
            if(!useGpu||!GpuVideo.Available)throw new NotSupportedException();
            if(decoder==IntPtr.Zero||decoderSequence!=id||decoderWidth!=w||decoderHeight!=h) {
                CloseDecoder();
                decoder=GpuVideo.Open(0,w,h);
                if(decoder==IntPtr.Zero)throw new NotSupportedException();
                decoderSequence=id;decoderWidth=w;decoderHeight=h;
            }
            image=Frame.Rent(w,h);
            var bits=image.LockBits(new Rectangle(0,0,w,h),ImageLockMode.WriteOnly,PixelFormat.Format32bppRgb);
            int result;
            try{result=GpuVideo.Decode(decoder,compressed,n,bits.Scan0,bits.Stride);}
            finally{image.UnlockBits(bits);}
            if(result<0)throw new NotSupportedException();
            if(result==0)return;
            if(x>=0&&x<w&&y>=0&&y<h){
                using(var canvas=Graphics.FromImage(image))canvas.FillEllipse(Brushes.OrangeRed,x-3,y-3,7,7);
            }
            Mode("H.264 · GPU");
            var frame=new Frame(image);image=null;QueueFrame(frame,gen);
        } catch(NotSupportedException){
            decoderFailed=true;CloseDecoder();
            if(active)Send(1,width,0);
            Mode("JPEG");
        } finally {if(image!=null)Frame.Return(image);}
    }
}
