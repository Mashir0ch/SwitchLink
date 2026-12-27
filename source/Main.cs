using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Runtime.InteropServices;
using System.Threading;
using System.Collections.Generic;
using System.Threading.Tasks;

partial class Link : Form {
 const int Port=48731;
 [DllImport("user32")] static extern bool SetProcessDPIAware();
 [STAThread] static void Main(){
  SetProcessDPIAware(); Application.EnableVisualStyles(); Application.Run(new Link());
 }
 TextBox ip=new TextBox();
 ComboBox display=new ComboBox(),key=new ComboBox(),size=new ComboBox();
 Button host=new Button(),join=new Button();
 Label status=new Label();
 Screen[] screens=Screen.AllScreens;
 TcpClient socket;
 TcpListener listener;
 SslStream tls;
 BinaryReader read;
 BinaryWriter write;
 volatile bool active;
 int width;
 void Row(Control c,string title,int y){
  Controls.Add(new Label{Text=title,Left=24,Top=y+5,Width=145,Height=26});
  c.SetBounds(170,y,277,30); Controls.Add(c);
  if(c is ComboBox)((ComboBox)c).DropDownStyle=ComboBoxStyle.DropDownList;
 }
 Link(){
  Text="SwitchLink   /   0.1"; Font=new Font("Segoe UI",10); ClientSize=new Size(475,432);
  FormBorderStyle=FormBorderStyle.FixedSingle; MaximizeBox=false;
  host.Text="Ноутбук  ·  разрешить подключение"; host.SetBounds(24,18,423,38);
  Controls.Add(host); Row(ip,"IP или пусто",76); 
  Row(display,"Монитор ПК",154); Row(key,"Переключение",193); Row(size,"Ширина потока",232);
  foreach(var s in screens) display.Items.Add(s.DeviceName+"   "+s.Bounds.Width+" × "+s.Bounds.Height);
  display.SelectedIndex=Math.Max(0,Array.FindIndex(screens,s=>!s.Primary));
  key.Items.AddRange(new object[]{"F8","F9","F10","F11","Pause","CapsLock"}); key.SelectedIndex=0;
  size.Items.AddRange(new object[]{"1280","1600","1920","960"}); size.SelectedIndex=0;
  join.Text="ПК  ·  подключиться"; join.SetBounds(24,279,423,38); Controls.Add(join);
  status.SetBounds(24,332,430,95); Controls.Add(status);
  status.Text="Оставь IP пустым для автоматического поиска. Для настройки заново сбрось пару на обоих устройствах.";
  host.Click+=(s,e)=>Start(true); join.Click+=(s,e)=>Start(false);
  var reset=new Button{Text="Сбросить пару и выйти",Left=24,Top=420,Width=423,Height=32,Tag="reset"};
  ClientSize=new Size(475,470);Controls.Add(reset);
  reset.Click+=(s,e)=>{File.Delete(config);Close();};
  Shown+=(s,e)=>{
   if(File.Exists(config))Restore();
   else if(Application.ExecutablePath.EndsWith("Laptop.exe",StringComparison.OrdinalIgnoreCase))Start(true);
   else if(Application.ExecutablePath.EndsWith("PC.exe",StringComparison.OrdinalIgnoreCase))Start(false);
  };
  FormClosing+=(s,e)=>{if(view!=null) HideView(); if(listener!=null)listener.Stop(); if(socket!=null)socket.Close();};
 }
 void Info(string text){Invoke(new Action(()=>status.Text=text));}
 static bool Local(IPAddress a){
  var b=a.GetAddressBytes();
  return b.Length==4 && (b[0]==10 || b[0]==192&&b[1]==168 || b[0]==172&&b[1]>=16&&b[1]<=31);
 }
 static string Pin(X509Certificate cert){
  using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(cert.GetRawCertData()),0,32).Replace("-","");
 }
 void Start(bool server){
  
  IPAddress addr=null;
  if(!server && ((ip.Text.Trim()!=""&&(!IPAddress.TryParse(ip.Text.Trim(),out addr)||!Local(addr))))){
   status.Text="Проверь локальный IPv4.";return;
  }
  width=int.Parse(size.Text); target=screens[display.SelectedIndex].Bounds;
  hot=(Keys)Enum.Parse(typeof(Keys),key.Text);
  foreach(Control c in Controls)if(!(c is Label)&&c.Tag==null)c.Enabled=false;
  if(server){
   foreach(Control c in Controls)if(c!=status&&c.Tag==null)c.Visible=false;
   status.SetBounds(22,40,430,360);status.Font=new Font("Segoe UI",21,FontStyle.Bold);
  }
  status.Text="Подготовка…";
  Task.Run(()=>{
   try{
    if(server)Serve();
    else{
     if(addr==null||paired)addr=Discover()??addr;
     if(addr==null){
      Info("Ищу ноутбук в домашней сети…");
      for(int i=0;i<30&&addr==null&&!IsDisposed;i++)addr=Discover();
      if(addr==null)throw new IOException("Запусти Settings.exe и введи IP вручную.");
     }
     Connect(addr); Open();
     tls=new SslStream(socket.GetStream(),false,(o,c,ch,err)=>c!=null&&(!paired||Pin(c)==fingerprint));
     tls.AuthenticateAsClient("SwitchLink",null,SslProtocols.Tls12,false);
     fingerprint=Pin(tls.RemoteCertificate); Streams();
     write.Write(paired?Convert.FromBase64String(token):new byte[32]);
     if(read.ReadByte()!=1)throw new IOException("Отказ");
     var secret=read.ReadBytes(32);
     if(secret.Length!=32)throw new IOException();
     token=Convert.ToBase64String(secret);Save(false);
     Invoke(new Action(Ready)); Receive();
    }
   }catch(Exception ex){
    if(!IsDisposed && IsHandleCreated)BeginInvoke(new Action(()=>{
     if(view!=null){HideView();UnregisterHotKey(Handle,1);}
     status.Text="Перезапусти приложение. "+ex.Message;
    }));
   }finally{if(socket!=null)socket.Close();if(listener!=null)listener.Stop();}
  });
 }
 void Open(){socket.NoDelay=true; socket.SendTimeout=4000;}
 void Streams(){read=new BinaryReader(tls);write=new BinaryWriter(tls);}
}
