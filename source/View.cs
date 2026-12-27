using System;
using System.Drawing;
using System.Windows.Forms;
using System.Runtime.InteropServices;
partial class Link {
 [DllImport("user32")] static extern bool RegisterHotKey(IntPtr h,int id,uint mod,uint vk);
 [DllImport("user32")] static extern bool UnregisterHotKey(IntPtr h,int id);
 [DllImport("user32")] static extern IntPtr GetForegroundWindow();
 [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr h);
 [DllImport("user32")] static extern bool RegisterRawInputDevices(Device[] d,uint n,uint size);
 [DllImport("user32")] static extern uint GetRawInputData(IntPtr h,uint cmd,byte[] buf,ref uint n,uint hdr);
 [StructLayout(LayoutKind.Sequential)]struct Device{public ushort page,usage;public uint flags;public IntPtr window;}
 class Viewer:Form{
  public Action<int,int> motion;
  protected override void WndProc(ref Message m){
   if(m.Msg==255){
    uint n=128;byte[] data=new byte[n];int h=8+2*IntPtr.Size;
    uint got=GetRawInputData(m.LParam,0x10000003,data,ref n,(uint)h);
    if(got<=128&&got>=h+24&&BitConverter.ToInt32(data,0)==0&&(data[h]&1)==0)
     motion(BitConverter.ToInt32(data,h+12),BitConverter.ToInt32(data,h+16));
   }
   base.WndProc(ref m);
  }
 }
 Viewer view; PictureBox picture; Rectangle target; Keys hot;
 Point before; IntPtr previous; bool game;
 Timer pulse=new Timer{Interval=1500};
 protected override void WndProc(ref Message m){
  if(m.Msg==786&&view!=null){
   if(active)HideView();
   else{
    previous=GetForegroundWindow();before=Cursor.Position;
    view.Bounds=target;view.Show();view.Bounds=target;view.Activate();SetForegroundWindow(view.Handle);
    if(GetForegroundWindow()!=view.Handle){view.Hide();status.Text="Windows не дала фокус. Повтори переключение.";return;}
    active=true; Send(1,width);Cursor.Clip=target;Cursor.Position=Center();
   }
  }
  base.WndProc(ref m);
 }
 Point Center(){return new Point(target.X+target.Width/2,target.Y+target.Height/2);}
 void HideView(){
  if(!active)return;
  active=false;Cursor.Clip=Rectangle.Empty;if(game)Cursor.Show();game=false;
  view.Hide();Cursor.Position=before;SetForegroundWindow(previous);Send(0);
  var old=picture.Image;picture.Image=null;if(old!=null)old.Dispose();
 }
 void Ready(){
  if(!RegisterHotKey(Handle,1,0x4000,(uint)hot))throw new Exception("Клавиша занята");
  status.Text="Подключено  ·  "+hot+" открыть / скрыть\nF5 режим мыши   F6 текст → ноутбук   F7 → ПК\nCtrl + Shift + Esc — выход из управления";
  view=new Viewer{FormBorderStyle=FormBorderStyle.None,StartPosition=FormStartPosition.Manual,TopMost=true,ShowInTaskbar=false,KeyPreview=true};
  picture=new PictureBox{Dock=DockStyle.Fill,BackColor=Color.Black,SizeMode=PictureBoxSizeMode.Zoom};
  view.Controls.Add(picture);
  view.motion=(x,y)=>{if(active&&game&&(x!=0||y!=0))Send(5,x,y);};
  if(!RegisterRawInputDevices(new[]{new Device{page=1,usage=2,window=view.Handle}},1,(uint)Marshal.SizeOf(typeof(Device))))status.Text+="\nRaw Input недоступен";
  view.Deactivate+=(s,e)=>HideView();
  view.FormClosing+=(s,e)=>{if(e.CloseReason==CloseReason.UserClosing){e.Cancel=true;HideView();}};
  view.KeyDown+=(s,e)=>{
   if(!active)return;e.Handled=true;
   if(e.KeyCode==hot)return;
   if(e.KeyCode==Keys.Escape&&e.Control&&e.Shift){HideView();return;}
   if(e.KeyCode==Keys.F5){
    game=!game;if(game){Cursor.Position=Center();Cursor.Hide();}else Cursor.Show();return;
   }
   if(e.KeyCode==Keys.F6){var bytes=System.Text.Encoding.UTF8.GetBytes(TextOut());Send(7,bytes.Length,0,bytes);return;}
   if(e.KeyCode==Keys.F7){Send(8);return;}
   Send(3,e.KeyValue,1);
  };
  view.KeyUp+=(s,e)=>{if(active)Send(3,e.KeyValue);};
  picture.MouseMove+=(s,e)=>{
   if(!active||game||picture.Image==null)return;
   var img=picture.Image;double scale=Math.Min((double)picture.Width/img.Width,(double)picture.Height/img.Height);
   double w=img.Width*scale,h=img.Height*scale;
   Send(4,(int)((e.X-(picture.Width-w)/2)*65536/w),(int)((e.Y-(picture.Height-h)/2)*65536/h));
  };
  picture.MouseDown+=(s,e)=>ButtonEvent(e,true);picture.MouseUp+=(s,e)=>ButtonEvent(e,false);
  view.MouseWheel+=(s,e)=>{if(active)Send(6,2048,e.Delta);};
  pulse.Tick+=(s,e)=>{if(socket.Connected)Send(9);else pulse.Stop();};pulse.Start();
 }
 void ButtonEvent(MouseEventArgs e,bool down){
  int f=e.Button==MouseButtons.Left?2:e.Button==MouseButtons.Right?8:e.Button==MouseButtons.Middle?32:0;
  if(active&&f!=0)Send(6,down?f:f*2);
 }
}
