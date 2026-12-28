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
 readonly AutoResetEvent next=new AutoResetEvent(false);
 int pending;
 volatile bool endingVideo;
 void ControlLoop(){
  var bounds=Screen.PrimaryScreen.Bounds;
  var current=socket;
  next.Reset();pending=0;endingVideo=false;
  var sender=Task.Run(()=>{try{Video(bounds);}catch{current.Close();}});
  try {
   while(true){
    int cmd=read.ReadInt32(),a=read.ReadInt32(),b=read.ReadInt32();
    if(cmd>=10){HandleExtra(cmd,a);continue;}
    if(cmd==0){active=false;ReleaseAll();next.Set();continue;}
    if(cmd==1){
     width=Math.Max(640,Math.Min(1920,a));
     if(!extended)Interlocked.Exchange(ref pending,0);
     active=true;next.Set();continue;
    }
    if(cmd==2){Acknowledge();next.Set();continue;}
    if(cmd==7){ReceiveText(a);continue;}
    if(cmd==9 || !active)continue;
    switch(cmd){
     case 3:Key(a,b!=0);break;
     case 4:Cursor.Position=new Point(bounds.X+(int)(bounds.Width*Clamp((double)a/65536,0,0.99999)),bounds.Y+(int)(bounds.Height*Clamp((double)b/65536,0,0.99999)));break;
     case 5:mouse_event(1,a,b,0,UIntPtr.Zero);break;
     case 6:Mouse(a,b);break;
    }
   }
  } finally {active=false;endingVideo=true;current.Close();next.Set();sender.Wait();}
 }
 void Acknowledge(){
  int n;
  do {n=Volatile.Read(ref pending);if(n==0)return;}
  while(Interlocked.CompareExchange(ref pending,n-1,n)!=n);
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
   if(n==int.MinValue){HandleExtra(read.ReadInt32(),read.ReadInt32());continue;}
   if(n<0){ReceiveText(-n);continue;}
   if(n==0||n>8388608)throw new IOException();
   int gen=Volatile.Read(ref generation);
   var frame=new Frame(read,n);
   Send(2);
   if(active && gen==Volatile.Read(ref generation)){
    frame.Decode();
    QueueFrame(frame,gen);
   } else frame.Dispose();
  }
 }
}
