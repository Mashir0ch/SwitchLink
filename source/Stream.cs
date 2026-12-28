using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Threading;
using System.Collections.Generic;
using System.Threading.Tasks;
partial class Link {
 [DllImport("user32")] static extern void keybd_event(byte k,byte scan,uint flags,UIntPtr extra);
 [DllImport("user32")] static extern void mouse_event(uint flags,int x,int y,int data,UIntPtr extra);
 [DllImport("user32")] static extern uint MapVirtualKey(uint key,uint mode);
 HashSet<int> held=new HashSet<int>(),buttons=new HashSet<int>();
 void Key(int k,bool down){
  if(k<1||k>254)return;
  if(down)held.Add(k);else if(!held.Remove(k))return;
  uint ext=(k>=33&&k<=46||k==163||k==165)?1u:0;
  keybd_event((byte)k,(byte)MapVirtualKey((uint)k,0),ext|(down?0u:2u),UIntPtr.Zero);
 }
 void Mouse(int f,int data){
  if(f==2||f==8||f==32)buttons.Add(f);
  else if(f!=2048 && !buttons.Remove(f/2))return;
  mouse_event((uint)f,0,0,data,UIntPtr.Zero);
 }
 void ReleaseAll(){
  foreach(var k in held.ToArray())Key(k,false);
  foreach(var b in buttons.ToArray())Mouse(b*2,0);
 }
 static double Clamp(double x,double lo,double hi){return Math.Max(lo,Math.Min(x,hi));}
 const int MaxText=262144;
 string TextOut(){return (string)Invoke(new Func<string>(()=> {
  try{var s=Clipboard.GetText();return s.Length<=MaxText?s:"";}catch{return "";}
 }));}
 void TextIn(int n){
  if(n<0||n>MaxText*4)throw new IOException();
  byte[] bytes=read.ReadBytes(n);
  if(n>0&&bytes.Length==n)Invoke(new Action(()=>{try{Clipboard.SetText(System.Text.Encoding.UTF8.GetString(bytes));}catch{}}));
 }
 AutoResetEvent next=new AutoResetEvent(false);
 void ControlLoop(){
  var bounds=Screen.PrimaryScreen.Bounds;
  var current=socket;
  next.Reset();
  var sender=Task.Run(()=>{try{Video(bounds);}catch{current.Close();}});
  try{
  while(true){
   int cmd=read.ReadInt32(),a=read.ReadInt32(),b=read.ReadInt32();
   if(cmd==0){active=false;ReleaseAll();continue;}
   if(cmd==1){width=Math.Max(640,Math.Min(1920,a));active=true;next.Set();continue;}
   if(cmd==9)continue;
   if(!active)continue;
   switch(cmd){
    case 2:next.Set();break;
    case 3:Key(a,b!=0);break;
    case 4:Cursor.Position=new Point(bounds.X+(int)(bounds.Width*Clamp((double)a/65536,0,0.99999)),bounds.Y+(int)(bounds.Height*Clamp((double)b/65536,0,0.99999)));break;
    case 5:mouse_event(1,a,b,0,UIntPtr.Zero);break;
    case 6:Mouse(a,b);break;
    case 7:TextIn(a);break;
    case 8:
     var bytes=System.Text.Encoding.UTF8.GetBytes(TextOut());
     if(bytes.Length>0)lock(write){write.Write(-bytes.Length);write.Write(bytes);}
     break;
   }
  }
 }
 finally{active=false; current.Close();next.Set();sender.Wait();}
 }
 void Video(Rectangle r){
  var codec=ImageCodecInfo.GetImageEncoders().First(c=>c.MimeType=="image/jpeg");
  using(var src=new Bitmap(r.Width,r.Height,PixelFormat.Format24bppRgb))
  using(var g=Graphics.FromImage(src))
  using(var buf=new MemoryStream())
  using(var opts=new EncoderParameters(1)){
   opts.Param[0]=new EncoderParameter(Encoder.Quality,78L);
   while(socket.Connected){
    if(!next.WaitOne(1000))continue;
    if(!active)continue;
    var clock=System.Diagnostics.Stopwatch.StartNew();
    int w=Math.Min(width,r.Width), h=Math.Max(1,w*r.Height/r.Width);
    g.CopyFromScreen(r.Location,Point.Empty,r.Size);
    using(var dst=new Bitmap(w,h,PixelFormat.Format24bppRgb)){
     using(var d=Graphics.FromImage(dst)){
      d.DrawImage(src,0,0,w,h);
      var p=Cursor.Position;
      if(r.Contains(p))d.FillEllipse(Brushes.OrangeRed,(p.X-r.X)*w/r.Width-3,(p.Y-r.Y)*h/r.Height-3,7,7);
     }
     buf.SetLength(0);dst.Save(buf,codec,opts);
     lock(write){write.Write((int)buf.Length);write.Write(buf.GetBuffer(),0,(int)buf.Length);}
    }
    int delay=17-(int)clock.ElapsedMilliseconds;if(delay>0)Thread.Sleep(delay);
   }
  }
 }
 void Send(int cmd,int a=0,int b=0,byte[] payload=null){
  try{lock(write){
   using(var ms=new MemoryStream()){
    var packet=new BinaryWriter(ms); packet.Write(cmd);packet.Write(a);packet.Write(b);
    if(payload!=null)packet.Write(payload);write.Write(ms.GetBuffer(),0,(int)ms.Length);
   }
  }}catch{var c=socket;if(c!=null)c.Close();}
 }
 void Receive(){
  while(true){
   int n=read.ReadInt32();
   if(n<0){TextIn(checked(-n));continue;}
   if(n==0||n>8388608)throw new IOException();
   var data=read.ReadBytes(n);
   if(active){
    Send(2);
    using(var ms=new MemoryStream(data))
    using(var frame=Image.FromStream(ms)){
     Invoke(new Action(()=>{
      if(!active)return;
      var old=picture.Image;picture.Image=new Bitmap(frame);if(old!=null)old.Dispose();
     }));
    }
   }
  }
 }
}
