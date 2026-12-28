using System;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

partial class Link {
    // Forward only system shortcuts consumed before WinForms receives a key event.
    // The local switch key and Ctrl+Shift+Esc stay with the PC.
    internal sealed class Shortcuts {
        readonly bool[] forwarded=new bool[256];
        internal bool Route(int vk,bool down,int hotkey) {
            if(vk<1 || vk>254 || vk==hotkey)return false;
            if(!down) {
                bool was=forwarded[vk]; forwarded[vk]=false; return was;
            }
            bool win=forwarded[91]||forwarded[92];
            bool alt=forwarded[164]||forwarded[165]||forwarded[18];
            bool modifier=vk==91||vk==92||vk==164||vk==165||vk==18;
            if(!modifier && !win && !alt && !forwarded[vk])return false;
            if(vk==17 || vk==16 || vk==27 && !alt || vk>=160 && vk<=163)return false;
            forwarded[vk]=true;
            return true;
        }
        internal void Reset(){Array.Clear(forwarded,0,forwarded.Length);}
    }
    delegate IntPtr ShortcutProc(int code,IntPtr message,IntPtr info);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr SetWindowsHookEx(int type,ShortcutProc proc,IntPtr module,uint thread);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr handle);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr handle,int n,IntPtr msg,IntPtr data);
    readonly Shortcuts shortcuts=new Shortcuts();
    IntPtr shortcutHandle;
    ShortcutProc shortcutCallback;
    void AttachShortcuts() {
        if(!active||view==null||shortcutHandle!=IntPtr.Zero||GetForegroundWindow()!=view.Handle)return;
        shortcutCallback=OnShortcut;
        shortcutHandle=SetWindowsHookEx(13,shortcutCallback,GetModuleHandle(null),0);
        if(shortcutHandle==IntPtr.Zero) {
            detail="Windows не разрешила передачу Alt и Win. Остальные клавиши доступны.";Invalidate();
        }
    }
    void DetachShortcuts(){
        if(shortcutHandle!=IntPtr.Zero && UnhookWindowsHookEx(shortcutHandle))shortcutHandle=IntPtr.Zero;
        shortcuts.Reset();
    }
    IntPtr OnShortcut(int code,IntPtr message,IntPtr data) {
        if(code==0 && active && !stop && !switching && view!=null && view.IsHandleCreated &&
           GetForegroundWindow()==view.Handle && (Marshal.ReadInt32(data,8)&16)==0) {
            int vk=Marshal.ReadInt32(data);
            bool down=message.ToInt32()==0x100||message.ToInt32()==0x104;
            if(shortcuts.Route(vk,down,(int)hot)){
                Send(3,vk,down?1:0);
                return new IntPtr(1);
            }
        }
        return CallNextHookEx(shortcutHandle,code,message,data);
    }

    // One writer off the UI thread. Combine only consecutive mouse moves;
    // key/button transitions and frame receipts preserve their exact order.
    internal sealed class InputQueue {
        readonly int[] ring=new int[3072];
        int start,used;
        internal bool Push(int cmd,int a,int b) {
            int end=(start+used)%ring.Length, tail=(end+ring.Length-3)%ring.Length;
            if(used>0 && (cmd==4||cmd==5) && ring[tail]==cmd) {
                ring[tail+1]=cmd==4?a:ring[tail+1]+a;
                ring[tail+2]=cmd==4?b:ring[tail+2]+b;
                return true;
            }
            if(used==ring.Length)return false;
            ring[end]=cmd;ring[end+1]=a;ring[end+2]=b;used+=3;
            return true;
        }
        internal int Drain(byte[] bytes) {
            int n=Math.Min(used,bytes.Length/12*3);
            int first=Math.Min(ring.Length-start,n);
            Buffer.BlockCopy(ring,start*4,bytes,0,first*4);
            if(first<n)Buffer.BlockCopy(ring,0,bytes,first*4,(n-first)*4);
            start=(start+n)%ring.Length;used-=n;return n*4;
        }
    }
    sealed class InputSender {
        readonly InputQueue q=new InputQueue();
        readonly BinaryWriter output;
        readonly TcpClient client;
        bool done;
        public InputSender(BinaryWriter writer,TcpClient connection) {
            client=connection;output=writer;
            new Thread(Pump){Name="SwitchLink input",IsBackground=true}.Start();
        }
        internal void Enqueue(int cmd,int a,int b) {
            lock(q){
                if(done)return;
                if(!q.Push(cmd,a,b))done=true;
                Monitor.Pulse(q);
            }
        }
        internal void Finish(){lock(q){done=true;Monitor.Pulse(q);}}
        void Pump(){
            byte[] batch=new byte[1536];
            try {
                while(true) {
                    int n=0;
                    lock(q){
                        while(!done && (n=q.Drain(batch))==0) Monitor.Wait(q);
                        if(done)break;
                    }
                    lock(output)output.Write(batch,0,n);
                }
            }catch(IOException){}catch(ObjectDisposedException){}
            finally{client.Close();}
        }
    }
    volatile InputSender inputSender;
    void Send(int cmd,int a=0,int b=0) {
        var sender=inputSender;
        if(sender!=null)sender.Enqueue(cmd,a,b);
    }
}
