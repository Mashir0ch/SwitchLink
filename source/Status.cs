using System;
using System.IO;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

partial class Link {
    const int Turbo=0,Classic=1,Hardware=2,VideoStatus=18;
    readonly ComboBox profiles=new ComboBox();
    int profile;
    string peerVersion="";
    bool modeReported;
    static readonly string[] Modes={"","JPEG","TurboJPEG","H.264 · GPU","DXGI · JPEG"};
    static readonly string AppTitle="SwitchLink "+Updater.VersionText;
    static readonly int CurrentTag=VersionTag(new Version(Updater.VersionText));
    static string ProfilePath {get{return Path.Combine(folder,"video-profile");}}

    void SetupVideoOptions(){
        Choice(profiles,"Видео на ПК",134);
        profiles.Items.AddRange(new object[]{"Плавный · TurboJPEG","Классический · как в 0.3","H.264 · экспериментальный"});
        int selected=Turbo;
        try{
            if(File.Exists(ProfilePath))int.TryParse(File.ReadAllText(ProfilePath),out selected);
        }catch(IOException){}catch(UnauthorizedAccessException){}
        profiles.SelectedIndex=selected>=Turbo&&selected<=Hardware?selected:Turbo;
        profiles.SelectedIndexChanged+=(s,e)=>{
            try{
                Directory.CreateDirectory(folder);
                File.WriteAllText(ProfilePath,profiles.SelectedIndex.ToString());
            }catch{updateHelp.Text="Настройка видео изменена до закрытия приложения.";}
        };
    }

    // The last int of the existing client Hello was reserved in releases before 0.5.
    // Send the extra status record only to clients that explicitly advertised it.
    internal static int VersionTag(Version v){
        return 0x53000000|(v.Major<<16)|(v.Minor<<8)|v.Build;
    }
    internal static string ParseTag(int tag){
        if((tag>>24)!=0x53)return "";
        return new Version((tag>>16)&255,(tag>>8)&255,tag&255).ToString(3);
    }
    internal static byte[] StatusPacket(string label){
        var bytes=new byte[5];
        Buffer.BlockCopy(BitConverter.GetBytes(CurrentTag),0,bytes,0,4);
        bytes[4]=(byte)Math.Max(0,Array.IndexOf(Modes,label));
        return bytes;
    }
    void ReportMode(){
        if(server && extended && peerVersion!="")Extra(write,VideoStatus,StatusPacket(modeLabel));
    }
    void ReadStatus(byte[] bytes){
        if(server||bytes.Length!=5||bytes[4]>=Modes.Length)throw new InvalidDataException();
        peerVersion=ParseTag(BitConverter.ToInt32(bytes,0));
        modeReported=bytes[4]!=0;
        if(modeReported)Mode(Modes[bytes[4]]);
        else Ui(RefreshTitles);
    }
    // Count distinct frames painted by the viewer, not incoming packets or monitor refreshes.
    internal sealed class PaintStats {
        long start,last,maxGap;
        int count;
        internal void Reset(long now){start=now;last=0;maxGap=0;count=0;}
        internal void Painted(long now){
            if(last!=0)maxGap=Math.Max(maxGap,now-last);
            last=now;count++;
        }
        internal string Sample(long now,long frequency){
            if(now-start<frequency)return null;
            int fps=(int)Math.Round(count*(double)frequency/(now-start));
            if(last!=0)maxGap=Math.Max(maxGap,now-last);
            string gap=last==0?"":"   ·   Макс. пауза "+Math.Round(1000d*maxGap/frequency)+" мс";
            start=now;count=0;maxGap=0;
            return fps+" FPS"+gap;
        }
    }
    readonly PaintStats paints=new PaintStats();
    Frame lastPainted;
    string stats="";
    void ResetStats(){
        paints.Reset(Stopwatch.GetTimestamp());lastPainted=null;stats="";
    }
    void CountPaint(){
        if(!active||shown==null||shown==lastPainted)return;
        lastPainted=shown;paints.Painted(Stopwatch.GetTimestamp());
    }
    void SampleStats(){
        if(!active||view==null)return;
        string result=paints.Sample(Stopwatch.GetTimestamp(),Stopwatch.Frequency);
        if(result==null)return;
        stats=result;
        if(windowed)view.Text=ViewerCaption+"   ·   F3  Монитор     F4  Во весь экран";
    }
    string ViewerCaption {
        get {
            string other=peerVersion==""?"":"   ·   Ноутбук "+peerVersion;
            return AppTitle+other+(modeLabel==""?"":"   ·   "+modeLabel)+(stats==""?"":"   ·   "+stats);
        }
    }
    void RefreshTitles(){
        Text=AppTitle+(connected && modeLabel!=""?"   ·   "+modeLabel:"");
        if(windowed&&view!=null)view.Text=ViewerCaption+"   ·   F3  Монитор     F4  Во весь экран";
        Invalidate();
    }
    void Mode(string value){
        if(closing || modeLabel==value)return;
        modeLabel=value;
        ReportMode();
        if(IsHandleCreated)BeginInvoke(new Action(RefreshTitles));
    }
    void DrawVersions(Graphics g){
        Draw(g,"SwitchLink",69,16,136,36,21,Ink,true);
        Draw(g,"v"+Updater.VersionText,205,19,90,32,15,Mint,true);
        string role=options?"НАСТРОЙКИ":busy?(server?"НОУТБУК":"ОСНОВНОЙ ПК"):"";
        Draw(g,role,348,20,160,29,12,Muted,true,true);
        if(!options&&connected){
            string other=peerVersion==""?"версия неизвестна":peerVersion;
            var color=other==Updater.VersionText?Muted:Color.FromArgb(255,201,107);
            Draw(g,"ПК "+(server?other:Updater.VersionText),73,145,204,21,13,server?color:Muted,true,true);
            Draw(g,"Ноутбук "+(server?Updater.VersionText:other),254,145,214,21,13,server?Muted:color,true,true);
        }
    }
}
