using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Reflection;
[assembly:AssemblyVersion("0.5.0.0")]
partial class Link : Form {
    [DllImport("user32")] static extern bool SetProcessDPIAware();
    [STAThread] static void Main(string[] args) {
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        bool updated=args.Length==1 && args[0]=="--updated";
        using(var mutex=new Mutex(false,@"Local\SwitchLink-2")) {
            bool locked;
            try{locked=mutex.WaitOne(updated?8000:0);}catch(AbandonedMutexException){locked=true;}
            if(!locked) {MessageBox.Show("SwitchLink уже открыт.",AppTitle);return;}
            try {
                if(updated) {
                    try {File.Delete(Application.ExecutablePath+".previous");}catch(IOException) {}catch(UnauthorizedAccessException) {}
                }
                Application.Run(new Link());
            } finally {mutex.ReleaseMutex();}
        }
    }
    const int Port=Lan.Port;
    Screen[] screens=Screen.AllScreens;
    volatile TcpClient socket;
    SslStream tls;
    BinaryReader read;
    BinaryWriter write;
    volatile bool active, stop;
    bool busy, connected, server;
    volatile bool closing;
    bool? queued;
    int width;
    string lastNetwork="";
    static string Pin(X509Certificate cert) {
        using(var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(cert.GetRawCertData())).Replace("-","");
    }
    void Ui(Action action) {
        if(!stop && IsHandleCreated) Invoke(new Action(()=>{if(!stop)action();}));
    }
    void CancelSession() {
        if(queued.HasValue){queued=null;Home("");return;}
        if(!busy) return;
        if(view!=null) RemoveViewer();
        stop=true;
        var current=socket;
        if(current!=null) current.Close();
        State("Останавливаю…","",false);
    }
    void Start(bool host) {
        if(busy||closing) return;
        initialAction=true;server=host;
        if(checking) {
            queued=host;State("Готовлю подключение","Сначала проверю обновления.",false);
            cancel.Text="Отмена";return;
        }
        profile=profiles.SelectedIndex;
        useGpu=host?!File.Exists(Path.Combine(folder,"no-gpu")):profile==Hardware;
        busy=true;stop=false;
        width=int.Parse(size.Text);target=screens[display.SelectedIndex].Bounds;
        hot=(Keys)Enum.Parse(typeof(Keys),key.Text);
        State(server?"Жду подключения":"Ищу ноутбук",server?"На ПК нажми «Найти ноутбук».":"На ноутбуке нажми «Ждать подключения».",false);
        Task.Run((Action)Run);
    }
    void Run() {
        string error="";
        try {
            using(var cert=server?Identity():null) {
                while(!stop) {
                    try {
                        if(!Find(cert)) {
                            if(!stop) error="Время ожидания истекло. Нажми «Ждать подключения» ещё раз.";
                            break;
                        }
                        if(stop) break;
                        OpenSession(cert);
                    } catch(InvalidDataException e) {error=e.Message;break;}
                    catch(AuthenticationException) {error="Не удалось проверить устройство. Если пара устарела, сбрось её на обоих устройствах.";break;}
                    catch(IOException) {if(!paired){error="Соединение прервано. Проверь, что на обоих устройствах одна версия.";break;}}
                    catch(SocketException e) {
                        if(!paired || e.SocketErrorCode==SocketError.AddressAlreadyInUse) {
                            error=e.SocketErrorCode==SocketError.AddressAlreadyInUse?"Порт занят. Закрой старую версию SwitchLink.":"Ошибка сети · "+e.SocketErrorCode;break;
                        }
                    } finally {
                        CloseDecoder();CloseFastDecoder();
                        if(socket!=null) socket.Close();
                        if(inputSender!=null){inputSender.Finish();inputSender=null;}
                        EndSharing();
                        if(tls!=null)try{tls.Dispose();}catch(IOException){}
                        tls=null;socket=null;
                        Ui(()=>{if(view!=null)RemoveViewer();connected=false;});
                    }
                    if(!stop) {
                        Ui(()=>State("Восстанавливаю связь","Оставь SwitchLink открытым на обоих устройствах.",false));
                        Thread.Sleep(900);
                    }
                }
            }
        } catch(Exception e) {error=e.GetBaseException().Message;}
        if(!closing && IsHandleCreated) BeginInvoke(new Action(()=>{
            busy=false;connected=false;
            Home(stop?"":error);
        }));
    }
    bool Find(X509Certificate2 cert) {
        var clock=Stopwatch.StartNew();
        var listener=server?new TcpListener(IPAddress.Any,Port):null;
        string identity=server?Pin(cert):paired?fingerprint:"";
        long lastTry=-4000;
        bool tcpBlocked=false;
        try {
            if(server) listener.Start();
            while(!stop) {
                // Refresh all bindings on Wi-Fi changes, including while waiting.
                using(var lan=new Lan(server,identity)) {
                    var routeInfo=lan.Networks;
                    for(int round=0;round<6 && !stop;round++) {
                        int sec=(int)clock.Elapsed.TotalSeconds;
                        if(server&&!paired&&sec>=120) return false;
                        lan.Announce();
                        string tip=server?"На ПК нажми «Найти ноутбук».":"На ноутбуке нажми «Ждать подключения».";
                        if(server&&!paired) tip+="  Осталось "+(120-sec)+" с.";
                        if(sec>=8) tip+="\nПроверь, что сеть частная и брандмауэр разрешает SwitchLink.";
                        if(tcpBlocked) tip="Ноутбук найден. Установить соединение пока не удалось. Проверь доступ SwitchLink в частной сети.";
                        if(lan.Problem!="") tip=lan.Problem+". "+tip;
                        Ui(()=>{lastNetwork=routeInfo;State(server?"Жду подключения":tcpBlocked?"Проверяю связь":"Ищу ноутбук",tip,false);});
                        if(!server && paired && clock.ElapsedMilliseconds-lastTry>=4000 &&
                           saved!=null && lan.Accepts(saved)) {
                            lastTry=clock.ElapsedMilliseconds;
                            if(TryConnect(saved))return true;
                        }
                        long until=clock.ElapsedMilliseconds+900;
                        do {
                            IPAddress peer=lan.Poll();
                            if(server && listener.Pending()) {
                                var candidate=listener.AcceptTcpClient();
                                if(lan.Accepts(((IPEndPoint)candidate.Client.RemoteEndPoint).Address)) {
                                    socket=candidate;return true;
                                }
                                candidate.Close();
                            }
                            if(!server && peer!=null) {
                                if(TryConnect(peer))return true;
                                tcpBlocked=true;break;
                            }
                            Thread.Sleep(40);
                        } while(!stop && clock.ElapsedMilliseconds<until);
                    }
                }
            }
            return false;
        } finally {if(listener!=null)listener.Stop();}
    }
    bool TryConnect(IPAddress peer) {
        var client=new TcpClient();
        try {
            var result=client.BeginConnect(peer,Port,null,null);
            using(var signal=result.AsyncWaitHandle) {
                for(int i=0;i<14&&!stop;i++) {
                    if(!signal.WaitOne(75))continue;
                    client.EndConnect(result);socket=client;saved=peer;return true;
                }
            }
        } catch(SocketException) {}
        finally {if(socket!=client)client.Close();}
        return false;
    }
    void OpenSession(X509Certificate2 cert) {
        Ui(()=>State("Подключаюсь","Проверяю устройство…",false));
        var connection=socket;
        connection.NoDelay=true;
        connection.SendTimeout=4000;
        connection.ReceiveTimeout=9000;
        if(server) {
            tls=new SslStream(connection.GetStream(),false);
            tls.AuthenticateAsServer(cert,false,SslProtocols.Tls12,false);
        } else {
            tls=new SslStream(connection.GetStream(),false,(o,c,ch,err)=>c!=null&&(!paired||Pin(c)==fingerprint));
            tls.AuthenticateAsClient("SwitchLink",null,SslProtocols.Tls12,false);
            fingerprint=Pin(tls.RemoteCertificate);
        }
        read=new BinaryReader(tls);write=new BinaryWriter(tls);
        Pair();
        decoderFailed=false;requestGpu=requestTurbo=false;modeLabel=peerVersion="";modeReported=false;
        if(stop)return;
        if(server) {
            Ui(()=>{connected=true;State("ПК подключён","Перетащи файлы сюда для отправки на ПК.",true);});
            try{ControlLoop();}finally{active=false;ReleaseAll();}
        } else {
            connection.ReceiveTimeout=0;
            inputSender=new InputSender(write,connection);
            Ui(()=>{Ready();connected=true;State("Ноутбук подключён",hot+"   Открыть или скрыть экран ноутбука\nF3   Монитор      F4   Окно      F5   Режим мыши",true);});
            if(!stop){Send(Hello,0,CurrentTag);Receive();}
        }
    }
}
