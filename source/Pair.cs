using System.Linq;
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Windows.Forms;
using System.Threading;
partial class Link {
 static string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SwitchLink");
 static string config=Path.Combine(folder,"pair.dat");
 string fingerprint="",token="";
 bool paired;
 byte[] Protect(byte[] bytes){return ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser);}
 byte[] Unprotect(byte[] bytes){return ProtectedData.Unprotect(bytes,null,DataProtectionScope.CurrentUser);}
 void Save(bool server){
  Invoke(new Action(()=>{
   Directory.CreateDirectory(folder);
   var data=string.Join("\n",server?"host":"client",ip.Text.Trim(),fingerprint,token,display.SelectedIndex.ToString(),key.SelectedIndex.ToString(),size.SelectedIndex.ToString());
   File.WriteAllBytes(config,Protect(System.Text.Encoding.UTF8.GetBytes(data)));
   paired=true;
  }));
 }
 void Restore(){
  if(!File.Exists(config))return;
  try{
   var data=System.Text.Encoding.UTF8.GetString(Unprotect(File.ReadAllBytes(config))).Split('\n');
   ip.Text=data[1];fingerprint=data[2];token=data[3];
   display.SelectedIndex=Math.Min(display.Items.Count-1,int.Parse(data[4]));
   key.SelectedIndex=int.Parse(data[5]);size.SelectedIndex=int.Parse(data[6]);
   paired=true;Start(data[0]=="host");
  }catch{status.Text="Не удалось загрузить пару. Сбрось настройки.";}
 }
 X509Certificate2 Identity(){
  Directory.CreateDirectory(folder);
  string path=Path.Combine(folder,"identity.dat");
  if(paired)return new X509Certificate2(Unprotect(File.ReadAllBytes(path)));
  using(var rsa=RSA.Create()){
   rsa.KeySize=2048;
   var req=new CertificateRequest("CN=SwitchLink",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
   using(var tmp=req.CreateSelfSigned(DateTimeOffset.Now.AddMinutes(-5),DateTimeOffset.Now.AddYears(5))){
    var bytes=tmp.Export(X509ContentType.Pfx);
    File.WriteAllBytes(path,Protect(bytes));return new X509Certificate2(bytes);
   }
  }
 }
 void Connect(IPAddress addr){
  Info("Ожидание ноутбука "+addr+"…");
  while(true){
   socket=new TcpClient();
   try{socket.Connect(addr,Port);return;}
   catch(SocketException){socket.Close();if(!paired||IsDisposed)throw;Thread.Sleep(1200);addr=Discover()??addr;}
  }
 }
 void Serve(){
  using(var cert=Identity()){
   var random=new byte[32];
   
   listener=new TcpListener(IPAddress.Any,Port);listener.Start();Advertise(Pin(cert));
   Info((paired?"Пара сохранена":"Первый ПК • 60 с")+"\nОжидание ПК\n"+string.Join("\n",System.Net.Dns.GetHostAddresses(System.Net.Dns.GetHostName()).Where(Local)));
   if(!paired&&!listener.Server.Poll(60000000,SelectMode.SelectRead))throw new IOException("Время вышло.");
   socket=listener.AcceptTcpClient();listener.Stop(); Open();
   var peer=((IPEndPoint)socket.Client.RemoteEndPoint).Address;
   if(!Local(peer))throw new IOException("Только локальная сеть");
   socket.ReceiveTimeout=10000;
   tls=new System.Net.Security.SslStream(socket.GetStream(),false);
   tls.AuthenticateAsServer(cert,false,System.Security.Authentication.SslProtocols.Tls12,false);
   Streams();
   byte[] auth=read.ReadBytes(32);
   if(auth.Length!=32)throw new IOException();
   if(paired){
    if(Convert.ToBase64String(auth)!=token)throw new IOException("Неверная пара");
   }else{
    if(auth.Any(b=>b!=0))throw new IOException("Сбрось пару на ПК");
    using(var rng=RandomNumberGenerator.Create())rng.GetBytes(random);
    token=Convert.ToBase64String(random);Save(true);
   }
   Info("Подключён "+peer+"\nДля прекращения доступа закрой окно.");
   write.Write((byte)1);write.Write(Convert.FromBase64String(token));socket.ReceiveTimeout=6000;
   try{ControlLoop();}finally{ReleaseAll();}
  }
 }
}
