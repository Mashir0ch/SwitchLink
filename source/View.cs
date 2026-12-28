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
  readonly byte[] raw=new byte[128];
  protected override bool IsInputKey(Keys keyData){
   switch(keyData & Keys.KeyCode){
    case Keys.Tab:case Keys.Up:case Keys.Down:case Keys.Left:case Keys.Right:return true;
   }
   return base.IsInputKey(keyData);
  }
  protected override void WndProc(ref Message m){
   if(m.Msg==255){
    uint n=128;byte[] data=raw;int h=8+2*IntPtr.Size;
    uint got=GetRawInputData(m.LParam,0x10000003,data,ref n,(uint)h);
    if(got<=128&&got>=h+24&&BitConverter.ToInt32(data,0)==0&&(data[h]&1)==0)
     motion(BitConverter.ToInt32(data,h+12),BitConverter.ToInt32(data,h+16));
   }
   base.WndProc(ref m);
  }
 }
 Viewer view; PictureBox picture; Rectangle target; Keys hot;
 Point before; IntPtr previous; bool game,windowed,switching;
 Rectangle savedWindow;
 readonly System.Collections.Generic.HashSet<Keys> toggles=new System.Collections.Generic.HashSet<Keys>();
 Timer pulse=new Timer{Interval=1500};
 protected override void WndProc(ref Message m){
  if(m.Msg==786&&view!=null){
   if(active)HideView();
   else{
    previous=GetForegroundWindow();before=Cursor.Position;
    if(!windowed)view.Bounds=target;
    else if(view.WindowState==FormWindowState.Minimized)view.WindowState=FormWindowState.Normal;
    view.Show();if(!windowed)view.Bounds=target;
    view.Activate();SetForegroundWindow(view.Handle);
    if(GetForegroundWindow()!=view.Handle){view.Hide();State("Ноутбук подключён","Windows не дала фокус. Повтори переключение.",true);return;}
    ResetStats();RefreshTitles();active=true;AttachShortcuts();StartStream();Confine();Cursor.Position=Center();
   }
  }
  base.WndProc(ref m);
 }
 Point Center(){return picture.PointToScreen(new Point(picture.Width/2,picture.Height/2));}
 void Confine() {
  Cursor.Clip=windowed&&!game?Rectangle.Empty:picture.RectangleToScreen(picture.ClientRectangle);
 }
 void FreeInput() {
  DetachShortcuts();toggles.Clear();
  Cursor.Clip=Rectangle.Empty;
  if(game)Cursor.Show();
  game=false;
  if(extended)Send(ReleaseInput);
 }
 void RegisterMouse() {
  if(!RegisterRawInputDevices(new[]{new Device{page=1,usage=2,window=view.Handle}},1,(uint)Marshal.SizeOf(typeof(Device))))
    lastNetwork+=" · Raw Input недоступен";
 }
 internal static Rectangle WindowBounds(Rectangle area) {
  int w=area.Width*4/5,h=area.Height*4/5;
  return new Rectangle(area.Left+(area.Width-w)/2,area.Top+(area.Height-h)/2,w,h);
 }
 void MoveView(bool nextScreen) {
  switching=true;
  try {
   FreeInput();
   var screen=Screen.FromControl(view);
   if(windowed && view.WindowState==FormWindowState.Normal)savedWindow=view.Bounds;
   if(nextScreen){
    var all=Screen.AllScreens;
    int i=Array.FindIndex(all,s=>s.DeviceName==screen.DeviceName);
    screen=all[(i+1)%all.Length];
   } else windowed=!windowed;
   target=screen.Bounds;
   view.WindowState=FormWindowState.Normal;
   view.TopMost=!windowed;
   view.FormBorderStyle=windowed?FormBorderStyle.Sizable:FormBorderStyle.None;
   if(windowed) {
    view.Text=ViewerCaption+"   ·   F3  Монитор     F4  Во весь экран     ·     Перетащи файлы сюда";
    view.Bounds=screen.WorkingArea.Contains(savedWindow)&&!savedWindow.IsEmpty?savedWindow:WindowBounds(screen.WorkingArea);
   } else view.Bounds=target;
   view.Activate();RegisterMouse();Confine();Cursor.Position=Center();
  } finally {switching=false;AttachShortcuts();}
 }
 void HideView(){
  if(!active)return;
  active=false;FreeInput();
  view.Hide();Cursor.Position=before;SetForegroundWindow(previous);Send(0);
  ClearFrames();ResetStats();
 }
 void RemoveViewer(){
  pulse.Stop();DetachShortcuts();
  UnregisterHotKey(Handle,1);
  HideView();
  view.Dispose();view=null;
 }
 void Ready(){
  if(!RegisterHotKey(Handle,1,0x4000,(uint)hot))throw new Exception("Клавиша занята");
  windowed=false;
  view=new Viewer{FormBorderStyle=FormBorderStyle.None,StartPosition=FormStartPosition.Manual,TopMost=true,ShowInTaskbar=false,KeyPreview=true};
  picture=new PictureBox{Dock=DockStyle.Fill,BackColor=Color.Black,SizeMode=PictureBoxSizeMode.Zoom};
  picture.Paint+=(s,e)=>CountPaint();
  view.Controls.Add(picture);
  view.motion=(x,y)=>{if(active&&game&&(x!=0||y!=0))Send(5,x,y);};
  RegisterMouse();DropTarget(picture);
  view.Activated+=(s,e)=>{if(!switching)AttachShortcuts();};
  view.Deactivate+=(s,e)=>{
   if(!active||switching)return;
   if(windowed)FreeInput();else HideView();
  };
  view.FormClosing+=(s,e)=>{if(e.CloseReason==CloseReason.UserClosing){e.Cancel=true;HideView();}};
  view.KeyDown+=(s,e)=>{
   if(!active)return;e.Handled=true;
   if(e.KeyCode==hot)return;
   if(e.KeyCode==Keys.Escape&&e.Control&&e.Shift){HideView();return;}
   if(e.KeyCode==Keys.F3||e.KeyCode==Keys.F4) {
    if(toggles.Contains(e.KeyCode))return;
    MoveView(e.KeyCode==Keys.F3);toggles.Add(e.KeyCode);return;
   }
   if(e.KeyCode==Keys.F5){
    if(!toggles.Add(e.KeyCode))return;
    game=!game;if(game){Cursor.Position=Center();Cursor.Hide();}else Cursor.Show();Confine();return;
   }
   if(e.Control&&e.KeyCode==Keys.V)SyncClipboard();
   Send(3,e.KeyValue,1);
  };
  view.KeyUp+=(s,e)=>{if(active && !toggles.Remove(e.KeyCode) && e.KeyCode!=hot)Send(3,e.KeyValue);};
  picture.MouseMove+=(s,e)=>{
   if(!active||game||picture.Image==null||!view.ContainsFocus)return;
   var img=picture.Image;double scale=Math.Min((double)picture.Width/img.Width,(double)picture.Height/img.Height);
   double w=img.Width*scale,h=img.Height*scale;
   Send(4,(int)((e.X-(picture.Width-w)/2)*65536/w),(int)((e.Y-(picture.Height-h)/2)*65536/h));
  };
  picture.MouseDown+=(s,e)=>ButtonEvent(e,true);picture.MouseUp+=(s,e)=>ButtonEvent(e,false);
  view.MouseWheel+=(s,e)=>{if(active)Send(6,2048,e.Delta);};
  pulse.Start();
 }
 void ButtonEvent(MouseEventArgs e,bool down){
  int f=e.Button==MouseButtons.Left?2:e.Button==MouseButtons.Right?8:e.Button==MouseButtons.Middle?32:0;
  if(active&&f!=0)Send(6,down?f:f*2);
 }
}
