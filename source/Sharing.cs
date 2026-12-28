using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;

partial class Link {
    const int Hello=10,TextPacket=11,FileBegin=12,FileData=13,FileEnd=14,FileCancel=15,FileAck=16,ReleaseInput=17;
    const int Chunk=32768;
    const long MaxFile=1024L*1024*1024;
    volatile bool extended;
    readonly System.Windows.Forms.Timer clipboardTimer=new System.Windows.Forms.Timer{Interval=55};
    readonly CheckBox shareText=new CheckBox();
    Button inbox;
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    uint sequence;
    string retryText;
    int retries;
    static string Incoming {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads","SwitchLink");}}
    static string NoSync {get{return Path.Combine(folder,"no-clipboard");}}
    void SetupSharing() {
        DropTarget(this);
        inbox=ActionButton(this,"Полученные файлы",32,299,228,50,false,()=>{
            try {Directory.CreateDirectory(Incoming);Process.Start("explorer.exe","\""+Incoming+"\"");}
            catch{Notice("Не удалось открыть папку загрузок");}
        });
        inbox.Visible=false;
        shareText.Text="Общий текстовый буфер";shareText.Font=Face(14);
        shareText.Bounds=Box(32,395,300,36);shareText.Visible=false;shareText.Checked=!File.Exists(NoSync);
        Controls.Add(shareText);
        shareText.CheckedChanged+=(s,e)=>{
            retryText=null;sequence=Sequence();
            try {
                Directory.CreateDirectory(folder);
                if(shareText.Checked)File.Delete(NoSync);
                else File.WriteAllText(NoSync,"off");
            } catch{Notice("Настройка буфера изменена до закрытия приложения");}
        };
        clipboardTimer.Tick+=(s,e)=>SyncClipboard();
    }
    static uint Sequence(){return Windows?GetClipboardSequenceNumber():0;}
    void SyncClipboard() {
        if(!extended||!connected||stop||!shareText.Checked)return;
        uint current=Sequence();
        if(current==sequence) {
            if(retryText!=null)ApplyText(retryText);
            return;
        }
        retryText=null;
        try {
            var data=Clipboard.GetDataObject();
            if(data==null)return;
            if(data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing",false) ||
               data.GetDataPresent(DataFormats.FileDrop,false) ||
               !data.GetDataPresent(DataFormats.UnicodeText,true)) {sequence=current;return;}
            string text=data.GetData(DataFormats.UnicodeText,true) as string;
            if(current!=Sequence())return;
            sequence=current;
            if(!string.IsNullOrEmpty(text)&&text.Length<=MaxText)
                Extra(write,TextPacket,Encoding.UTF8.GetBytes(text));
        } catch(ExternalException){} // The owner may still have the clipboard open.
    }
    void ApplyText(string text) {
        if(!extended||!shareText.Checked||stop||string.IsNullOrEmpty(text))return;
        try {
            Clipboard.SetText(text,TextDataFormat.UnicodeText);
            sequence=Sequence();retryText=null;
        } catch(ExternalException) {retryText=retries++<8?text:null;}
    }
    void ReceiveText(int n) {
        if(n<0||n>MaxText*4)throw new InvalidDataException();
        string text=Encoding.UTF8.GetString(ReadExact(n));
        if(text.Length<=MaxText)Ui(()=>{retries=0;ApplyText(text);});
    }
    void EndSharing() {
        extended=false;
        if(incoming!=null){incoming.Dispose();incoming=null;}
        var outgoing=transfer;
        if(outgoing!=null)outgoing.Signal(false);
        if(!closing && IsHandleCreated)Invoke(new Action(()=>{
            clipboardTimer.Stop();retryText=null;shareText.Visible=false;inbox.Visible=false;
            transfer=null;
        }));
    }
    byte[] ReadExact(int n) {
        var data=read.ReadBytes(n);
        if(data.Length!=n)throw new EndOfStreamException();
        return data;
    }
    // Old clients never send Hello. Only negotiated peers see extension packets.
    bool Extra(BinaryWriter dest,int cmd,byte[] body=null) {
        if(dest==null||!extended||dest!=write||stop)return false;
        int n=body==null?0:body.Length;
        byte[] packet=new byte[n+12];
        Buffer.BlockCopy(BitConverter.GetBytes(server?int.MinValue:cmd),0,packet,0,4);
        Buffer.BlockCopy(BitConverter.GetBytes(server?cmd:n),0,packet,4,4);
        if(server)Buffer.BlockCopy(BitConverter.GetBytes(n),0,packet,8,4);
        if(n>0)Buffer.BlockCopy(body,0,packet,12,n);
        var current=socket;
        try {
            lock(dest){
                if(!extended||dest!=write||stop)return false;
                dest.Write(packet);
            }
            return true;
        } catch{if(current!=null&&dest==write)current.Close();return false;}
    }
    void HandleExtra(int cmd,int n,int tag=0) {
        if(cmd==Hello && n==0 && !extended) {
            extended=true;
            if(server){peerVersion=ParseTag(tag);Extra(write,Hello);ReportMode();}
            Ui(()=>{
                sequence=Sequence();clipboardTimer.Start();shareText.Visible=true;
                inbox.Visible=true;cancel.Bounds=Box(272,299,232,50);
                if(!server)detail=hot+"   Экран     F3   Монитор     F4   Окно     F5   Мышь\nПеретащи файлы сюда или в окно ноутбука.";
                Invalidate();
            });
            return;
        }
        if(!extended)throw new InvalidDataException("Требуется обновить оба устройства.");
        if(cmd==TextPacket){ReceiveText(n);return;}
        if(n<0||n>Chunk)throw new InvalidDataException();
        byte[] bytes=ReadExact(n);
        switch(cmd) {
            case VideoStatus:ReadStatus(bytes);break;
            case ReleaseInput:if(server)ReleaseAll();break;
            case FileBegin:
                if(incoming!=null || n<=8 || n>1032)throw new InvalidDataException();
                try {
                    string name=Encoding.UTF8.GetString(bytes,8,n-8);
                    incoming=new IncomingFile(Incoming,name,BitConverter.ToInt64(bytes,0));
                    Notice("Получаю файл…");Extra(write,FileAck,new byte[]{1});
                } catch(Exception) {Extra(write,FileAck,new byte[]{0});Notice("Не удалось принять файл");}
                break;
            case FileData:
                if(incoming==null)throw new InvalidDataException();
                incoming.Append(bytes);
                break;
            case FileEnd:
                if(incoming==null)throw new InvalidDataException();
                try {
                    string name=incoming.Commit();
                    Notice("Получено · "+name);
                    Extra(write,FileAck,new byte[]{1});
                } catch(Exception) {Extra(write,FileAck,new byte[]{0});Notice("Не удалось сохранить файл");}
                finally {incoming.Dispose();incoming=null;}
                break;
            case FileCancel:
                if(incoming!=null){incoming.Dispose();incoming=null;}
                Notice("Передача прервана");break;
            case FileAck:
                var outgoing=transfer;
                if(outgoing!=null)outgoing.Signal(n==1 && bytes[0]==1);
                break;
            default:throw new InvalidDataException();
        }
    }

    sealed class IncomingFile:IDisposable {
        readonly string dir,name,temp;
        readonly long size;
        FileStream file;
        internal IncomingFile(string directory,string filename,long length) {
            if(length<0||length>MaxFile||string.IsNullOrWhiteSpace(filename)||filename.Length>170 ||
               filename.EndsWith(".")||filename!=filename.Trim()||
               filename.IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
               filename.IndexOfAny(new[]{'/', '\\', ':', '\u202e'})>=0 ||
               Regex.IsMatch(filename,@"^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9]) *(\.|$)",RegexOptions.IgnoreCase))
                throw new InvalidDataException();
            size=length;dir=directory;name=filename;
            Directory.CreateDirectory(dir);
            temp=Path.Combine(dir,Guid.NewGuid().ToString("N")+".part");
            file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        }
        internal void Append(byte[] bytes) {
            if(file.Position+bytes.Length>size)throw new InvalidDataException();
            file.Write(bytes,0,bytes.Length);
        }
        internal string Commit() {
            if(file.Position!=size)throw new InvalidDataException();
            file.Dispose();file=null;
            if(Windows) {
                try {File.WriteAllText(temp+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n");}
                catch(NotSupportedException){}catch(IOException){}
            }
            string dest=name;
            for(int i=1;File.Exists(Path.Combine(dir,dest))||Directory.Exists(Path.Combine(dir,dest));i++)
                dest=Path.GetFileNameWithoutExtension(name)+" ("+i+")"+Path.GetExtension(name);
            File.Move(temp,Path.Combine(dir,dest));
            return dest;
        }
        public void Dispose() {
            if(file!=null)file.Dispose();
            try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    sealed class Outgoing {
        readonly AutoResetEvent ack=new AutoResetEvent(false);
        bool ok;
        internal void Signal(bool accepted){ok=accepted;ack.Set();}
        internal void Wait(){
            if(!ack.WaitOne(20000)||!ok)throw new IOException();
        }
    }
    IncomingFile incoming;
    volatile Outgoing transfer;
    void Notice(string text) {
        if(closing||!IsHandleCreated)return;
        BeginInvoke(new Action(()=>{
            if(!connected)return;
            detail=text+"\nПапка на получателе · Загрузки / SwitchLink";
            if(view!=null && windowed)view.Text=ViewerCaption+"   ·   "+text;
            Invalidate();
        }));
    }
    void DropTarget(Control control) {
        control.AllowDrop=true;
        control.DragEnter+=(s,e)=>{
            e.Effect=extended && connected && transfer==null && e.Data.GetDataPresent(DataFormats.FileDrop)
                ?DragDropEffects.Copy:DragDropEffects.None;
        };
        control.DragDrop+=(s,e)=>{
            if(transfer!=null||!extended||stop)return;
            var files=e.Data.GetData(DataFormats.FileDrop) as string[];
            if(files==null || files.Length==0)return;
            var job=new Outgoing();transfer=job;
            var dest=write;
            Task.Run(()=>SendFiles(job,dest,files));
        };
    }
    void SendFiles(Outgoing job,BinaryWriter dest,string[] files) {
        try {
            int done=0;
            foreach(string path in files) {
                using(var file=File.OpenRead(path)) {
                    if(file.Length>MaxFile)throw new IOException();
                    var header=BitConverter.GetBytes(file.Length).Concat(Encoding.UTF8.GetBytes(Path.GetFileName(path))).ToArray();
                    if(!Extra(dest,FileBegin,header))return;
                    job.Wait();
                    byte[] data=new byte[Chunk];int count;
                    var progress=Stopwatch.StartNew();
                    Notice("Отправляю "+(done+1)+" из "+files.Length);
                    while((count=file.Read(data,0,data.Length))>0) {
                        if(!Extra(dest,FileData,count==Chunk?data:data.Take(count).ToArray()))return;
                        if(progress.ElapsedMilliseconds>400) {
                            Notice("Отправляю "+(done+1)+" из "+files.Length+"   ·   "+(100*file.Position/file.Length)+" %");
                            progress.Restart();
                        }
                        if(active)Thread.Sleep(6);
                    }
                    if(!Extra(dest,FileEnd))return;
                    job.Wait();done++;
                }
            }
            Notice("Передано файлов · "+done);
        } catch(Exception) {
            if(dest==write && !stop) {
                Extra(dest,FileCancel);
                Notice("Передача прервана. Только файлы до 1 ГиБ каждый.");
            }
        } finally {if(transfer==job)transfer=null;}
    }
}
