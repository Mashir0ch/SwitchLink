using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.Threading.Tasks;

partial class Link {
    static readonly Color Ink=Color.FromArgb(234,241,252), Muted=Color.FromArgb(161,178,204),
        Mint=Color.FromArgb(80,225,182), Night=Color.FromArgb(14,20,33),
        Tile=Color.FromArgb(26,36,55), Line=Color.FromArgb(50,65,88);
    string title,detail,updateText="Проверяю обновления…";
    float scale;
    bool options,checking,initialAction;
    int tick;
    readonly Timer animate=new Timer{Interval=120};
    readonly ComboBox display=new ComboBox(), key=new ComboBox(), size=new ComboBox();
    Button pc,laptop,cancel,settings,reset,check;

    Label updateHelp;
    Panel prefs=new Panel();
    int Px(int n){return (int)Math.Round(n*scale);}
    Rectangle Box(int x,int y,int w,int h){return new Rectangle(Px(x),Px(y),Px(w),Px(h));}
    Font Face(int n,bool bold=false){return new Font("Segoe UI",n*scale,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);}
    Button ActionButton(Control parent,string text,int x,int y,int w,int h,bool primary,Action action) {
        var b=new Button{Bounds=Box(x,y,w,h),Text=text,FlatStyle=FlatStyle.Flat,
            BackColor=primary?Mint:Tile,ForeColor=primary?Night:Ink,Font=Face(15,true),
            Cursor=Cursors.Hand,UseVisualStyleBackColor=false};
        b.FlatAppearance.BorderSize=0;
        b.FlatAppearance.MouseOverBackColor=primary?Color.FromArgb(125,240,201):Line;
        b.Click+=(s,e)=>action();parent.Controls.Add(b);return b;
    }
    Label Caption(string text,int x,int y,int w,int h) {
        var l=new Label{Text=text,Bounds=Box(x,y,w,h),Font=Face(14),ForeColor=Muted,BackColor=Night};
        prefs.Controls.Add(l);return l;
    }
    void Choice(ComboBox c,string label,int y) {
        Caption(label,0,y+3,156,27);
        c.DropDownStyle=ComboBoxStyle.DropDownList;c.Font=Face(15);c.FlatStyle=FlatStyle.Flat;
        c.BackColor=Tile;c.ForeColor=Ink;c.Bounds=Box(165,y,307,32);prefs.Controls.Add(c);
    }
    public Link() {
        using(var g=CreateGraphics()) scale=g.DpiX/96f;
        AutoScaleMode=AutoScaleMode.None;DoubleBuffered=true;
        Text="SwitchLink";StartPosition=FormStartPosition.CenterScreen;
        FormBorderStyle=FormBorderStyle.FixedSingle;MaximizeBox=false;
        ClientSize=new Size(Px(536),Px(466));BackColor=Night;ForeColor=Ink;
        pc=ActionButton(this,"Найти ноутбук",32,299,229,50,true,()=>Start(false));
        laptop=ActionButton(this,"Ждать подключения",275,299,229,50,false,()=>Start(true));
        cancel=ActionButton(this,"Остановить поиск",32,299,472,50,false,CancelSession);
        settings=ActionButton(this,"Настройки",376,393,128,40,false,()=>ShowOptions(true));
        prefs.Bounds=Box(32,74,472,375);prefs.BackColor=Night;Controls.Add(prefs);
        Choice(display,"Монитор ПК",8);Choice(key,"Переключение",50);Choice(size,"Ширина, пикс.",92);
        for(int i=0;i<screens.Length;i++) {
            var s=screens[i];display.Items.Add((i+1)+"   ·   "+s.Bounds.Width+" × "+s.Bounds.Height+(s.Primary?"    Основной":""));
        }
        display.SelectedIndex=Math.Max(0,Array.FindIndex(screens,s=>!s.Primary));
        key.Items.AddRange(new object[]{"F8","F9","F10","F11","Pause","CapsLock"});key.SelectedIndex=0;
        size.Items.AddRange(new object[]{"1280","1600","1920","960"});size.SelectedIndex=0;
        Caption("Обновления  ·  GitHub",0,160,262,25);
        check=ActionButton(prefs,"Проверить",324,154,148,36,false,()=>CheckUpdate(false));
        updateHelp=Caption("",0,204,472,58);
        Caption("При запуске SwitchLink сам проверяет и ставит обновления.",0,258,472,45);
        reset=ActionButton(prefs,"Забыть пару",0,315,184,45,false,Forget);
        ActionButton(prefs,"Готово",258,315,214,45,true,()=>ShowOptions(false));
        prefs.Visible=false;SetupSharing();
        pulse.Tick+=(s,e)=>{if(socket!=null&&socket.Connected)Send(9);else pulse.Stop();};
        animate.Tick+=(s,e)=>{tick++;Invalidate(Box(215,102,106,32));};
        Shown+=(s,e)=>{
            Restore();Home("");CheckUpdate(true);
        };
        FormClosing+=(s,e)=>{closing=true;CancelSession();};
    }
    void Forget() {
        if(busy)return;
        if(MessageBox.Show(this,"Забыть это устройство? Сбрось пару и на втором устройстве.","SwitchLink",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
        File.Delete(config);paired=false;token=fingerprint="";saved=null;reset.Visible=false;
    }
    void ShowOptions(bool show) {
        if(busy) return;
        options=show;prefs.Visible=show;
        if(show) {
            pc.Visible=laptop.Visible=cancel.Visible=settings.Visible=false;
            reset.Visible=File.Exists(config);initialAction=true;
            updateHelp.Text=updateText;
            prefs.BringToFront();Invalidate();
        } else {
            try{if(paired)Save(pairedHost);}catch(Exception ex){updateHelp.Text=ex.Message;return;}
            Home("");
        }
    }
    void Home(string message) {
        animate.Stop();cancel.Visible=false;
        settings.Visible=true;
        pc.Visible=!paired||!pairedHost;laptop.Visible=!paired||pairedHost;
        pc.Bounds=Box(32,299,paired?472:229,50);
        laptop.Bounds=Box(paired?32:275,299,paired?472:229,50);
        title=paired?"Пара сохранена":"Где открыт SwitchLink?";
        detail=message!=""?message:paired?"Чтобы снова подключиться, нажми кнопку ниже.":
            "На ПК выбери «Найти ноутбук», на ноутбуке — «Ждать подключения». Используй только доверенную сеть.";
        Invalidate();
    }
    void State(string heading,string text,bool ready) {
        title=heading;detail=text;pc.Visible=laptop.Visible=settings.Visible=false;
        if(!ready||!extended)cancel.Bounds=Box(32,299,472,50);
        cancel.Visible=true;cancel.Text=ready?"Отключить":server?"Прекратить ожидание":"Остановить поиск";
        animate.Enabled=!ready;Invalidate();
    }
    void Draw(Graphics g,string text,int x,int y,int w,int h,int font,Color color,bool bold=false,bool center=false) {
        using(var f=new Font("Segoe UI",font,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
        using(var b=new SolidBrush(color))
        using(var fmt=new StringFormat{Alignment=center?StringAlignment.Center:StringAlignment.Near,
            LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter})
            g.DrawString(text,f,b,new RectangleF(x,y,w,h),fmt);
    }
    protected override void OnPaint(PaintEventArgs e) {
        var g=e.Graphics;g.ScaleTransform(scale,scale);g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var pen=new Pen(Line,1))
        using(var accent=new Pen(Mint,3))
        using(var green=new SolidBrush(Mint))
        using(var grey=new SolidBrush(Line)) {
            g.DrawArc(accent,34,27,17,17,65,230);g.DrawArc(accent,44,27,17,17,-115,230);
            Draw(g,"SwitchLink",69,16,206,36,21,Ink,true);
            Draw(g,options?"НАСТРОЙКИ":busy?(server?"НОУТБУК":"ОСНОВНОЙ ПК"):"ВЕРСИЯ  "+Updater.VersionText,348,20,160,29,12,Muted,true,true);
            if(options)return;
            g.DrawLine(pen,32,63,504,63);g.DrawLine(pen,32,376,504,376);
            using(var left=new Pen(connected||!server&&busy?Mint:Muted,2.4f))
            using(var right=new Pen(connected||server&&busy?Mint:Muted,2.4f)) {
                g.DrawRectangle(left,144,96,62,38);g.DrawLine(left,175,134,175,144);g.DrawLine(left,161,144,189,144);
                g.DrawRectangle(right,333,100,55,36);g.DrawLine(right,324,141,397,141);
                for(int i=0;i<6;i++)g.FillEllipse(connected||busy&&(tick%6==i)?green:grey,225+i*16,116,6,6);
            }
            Draw(g,title,18,161,500,44,26,Ink,true,true);
            Draw(g,detail,30,207,476,78,15,Muted,false,true);
            Draw(g,updateText,30,389,340,46,13,Muted);
            if(busy) Draw(g,lastNetwork==""?"Домашняя сеть":lastNetwork,372,389,134,46,13,Mint,false,true);
        }
    }
}
