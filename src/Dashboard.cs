using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Fabrik
{
    internal sealed class Dashboard : Form
    {
        private readonly Recorder r;
        private readonly Timer timer = new Timer { Interval=350 };
        private readonly Button mark, folder, sensor, connect;
        private Pairing pair;
        private bool hotkey;
        private int rev=-1;
        private string status="";
        private readonly Color bg=C(0x10161d), surface=C(0x19232e), line=C(0x2d3b49), white=C(0xeaf0f6),
            muted=C(0xacbdcd), mint=C(0x5ae0cc), amber=C(0xffbf66), blue=C(0x83baff), red=C(0xff897f);
        private const int KeyId=177;
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,uint key);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd,int id);
        private static Color C(int rgb) { return Color.FromArgb(unchecked((int)0xff000000)|rgb); }
        private readonly float scale;
        public Dashboard(Recorder recorder, bool precise, bool preview=false)
        {
            r=recorder;
            AutoScaleMode=AutoScaleMode.None;
            using (var gfx=CreateGraphics()) scale=Math.Min(gfx.DpiX/96f,1.8f);
            Text="Factognose  "+Updates.Current.ToString(3)+"  /  Factorio-Verbindungsmonitor";
            BackColor=bg;
            DoubleBuffered=true;
            ResizeRedraw=true;
            StartPosition=FormStartPosition.CenterScreen;
            var bounds=Screen.FromControl(this).WorkingArea;
            ClientSize=new Size(Math.Min(bounds.Width-40,(int)(1040*scale)),Math.Min(bounds.Height-70,(int)(785*scale)));
            MinimumSize=new Size(Math.Min(bounds.Width-30,(int)(885*scale)),Math.Min(bounds.Height-55,(int)(675*scale)));
            mark=ButtonFor("Hänger markieren",amber,bg,(o,e)=>{ r.Mark(); Invalidate(); });
            folder=ButtonFor("Messordner",line,white,(o,e)=>{
                try { if (Directory.Exists(r.Folder)) Process.Start(new ProcessStartInfo(r.Folder){UseShellExecute=true}); }
                catch (Exception) { MessageBox.Show(r.Folder,"Messordner"); }
            });
            sensor=ButtonFor("Spiel-UDP aktivieren",line,white,(o,e)=>{
                if (!r.Link.Started) { r.Link.Start(); return; }
                string path=Path.Combine(r.Folder,"Bericht.txt");
                try
                {
                    if (!File.Exists(path)) return;
                    using(var report=new Form { Text="Messbericht  /  Momentaufnahme", StartPosition=FormStartPosition.CenterParent,
                        Size=new Size((int)(810*scale),(int)(575*scale)),MinimizeBox=false })
                    using(var field=new TextBox { Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,
                        Font=new Font("Segoe UI",14*scale,FontStyle.Regular,GraphicsUnit.Pixel),BackColor=surface,ForeColor=white,
                        Text=File.ReadAllText(path),BorderStyle=BorderStyle.None,WordWrap=true })
                    {
                        report.Controls.Add(field);
                        report.Shown+=(sender,ev)=>field.Select(0,0);
                        report.ShowDialog(this);
                    }
                }
                catch (IOException) { MessageBox.Show("Bericht wird gerade aktualisiert."); }
            });
            connect=ButtonFor("PC verbinden",mint,bg,(o,e)=>PairDialog());
            LayoutButtons();
            Resize+=(o,e)=>LayoutButtons();
            Shown+=(o,e)=>{
                if (preview) { mark.Text="Markieren   Strg+Shift+F8"; sensor.Text="Spiel-UDP aktiv"; return; }
                hotkey=RegisterHotKey(Handle,KeyId,0x4006,(uint)Keys.F8);
                mark.Text=hotkey?"Markieren   Strg+Shift+F8":"Hänger markieren";
                if (precise) r.Link.Start();
                r.Start();
                timer.Start();
            };
            timer.Tick+=(o,e)=>{
                if (WindowState==FormWindowState.Minimized) return;
                sensor.Text=r.Link.Started ? "Bericht ansehen" : "Spiel-UDP aktivieren";
                if (pair!=null || r.Revision!=rev || status!=r.Link.State)
                { rev=r.Revision; status=r.Link.State; Invalidate(); }
            };
            FormClosed+=(o,e)=>{ pair?.Dispose(); timer.Stop(); if (hotkey) UnregisterHotKey(Handle,KeyId); timer.Dispose(); };
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg==0x312 && (int)m.WParam==KeyId) { r.Mark(); return; }
            base.WndProc(ref m);
        }
        private Button ButtonFor(string title,Color background,Color foreground,EventHandler click)
        {
            var b=new Button { Text=title, FlatStyle=FlatStyle.Flat, BackColor=background, ForeColor=foreground,
                Font=new Font("Segoe UI",13*scale,FontStyle.Bold,GraphicsUnit.Pixel), Cursor=Cursors.Hand,
                UseVisualStyleBackColor=false };
            b.FlatAppearance.BorderSize=0;
            b.Click+=click;
            Controls.Add(b);
            return b;
        }
        private void LayoutButtons()
        {
            int w=ClientSize.Width;
            connect.SetBounds(w-(int)(177*scale),ClientSize.Height-(int)(46*scale),(int)(155*scale),(int)(35*scale));
            int edge=w-(int)(22*scale);
            foreach (var b in new[]{mark,folder,sensor})
            {
                int width=(int)((b==mark?200:b==folder?120:180)*scale);
                b.SetBounds(edge-width,(int)(19*scale),width,(int)(36*scale));
                edge-=width+(int)(9*scale);
            }
        }

        private void PairDialog()
        {
            using(var f=new Form{ Text="Factognose  /  Zwei PCs",BackColor=bg,ForeColor=white,
                Font=new Font("Segoe UI",10f),ClientSize=new Size(525,303),AutoScaleMode=AutoScaleMode.Dpi,
                FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterParent,
                MaximizeBox=false,MinimizeBox=false })
            {
                var heading=new Label{Text=pair==null?"Messungen verbinden":pair.Master?"Masteranalyse auf diesem PC":"Freigabe an den Master",
                    Font=new Font("Segoe UI",15f,FontStyle.Bold),Bounds=new Rectangle(22,16,480,38)};
                var help=new Label{Bounds=new Rectangle(24,62,478,95),ForeColor=muted,
                    Text="Als Master empfängst du Messwerte und speicherst den Vergleich lokal. Zum Beitreten Code einfügen. Mit „Freigeben“ sendest du Zeit, Spielrolle, UDP-Werte, Pings, CPU, Fehler und Markierungen dieser Sitzung verschlüsselt über Cloudflare an den Master."};
                var input=new TextBox{Bounds=new Rectangle(24,163,334,32),Font=new Font("Consolas",13f),
                    BackColor=surface,ForeColor=white,MaxLength=64};
                var note=new Label{Bounds=new Rectangle(24,200,478,41),ForeColor=amber,
                    Text="Der Code ist privat. Trennen oder Schließen beendet die Freigabe."};
                var create=new Button{Bounds=new Rectangle(24,245,224,40),Text="Als Master starten",FlatStyle=FlatStyle.Flat,BackColor=line};
                var join=new Button{Bounds=new Rectangle(260,245,240,40),Text="Beitreten und freigeben",FlatStyle=FlatStyle.Flat,BackColor=mint,ForeColor=bg};
                var copy=new Button{Bounds=new Rectangle(369,160,130,34),Text="Kopieren",FlatStyle=FlatStyle.Flat,BackColor=line};
                f.Controls.AddRange(new Control[]{heading,help,input,note,create,join,copy});
                Action refresh=()=>{
                    bool active=pair!=null;
                    copy.Visible=active && pair.Master;
                    input.ReadOnly=active;
                    if(active){
                        heading.Text=pair.Master?"Masteranalyse auf diesem PC":"Freigabe an den Master";
                        help.Text=pair.Master?"Schicke den Code privat an deinen Mitspieler. Er wählt „PC verbinden“, fügt den Code ein und bestätigt die Freigabe. Der zeitliche Vergleich landet automatisch im Messordner.":"Deine Messwerte und Markierungen werden an den Master übertragen, sobald er verbunden ist. Beide Rechner zeichnen lokal weiter auf.";
                        input.Text=pair.Master?pair.Invite.Code:"Freigabe aktiv";
                        create.Text="Trennen"; join.Text="Fertig";
                    }
                    connect.Text=active?"Sitzung verwalten":"PC verbinden";
                    Invalidate();
                };
                copy.Click+=(o,e)=>{try { Clipboard.SetText(input.Text); copy.Text="Kopiert"; }catch(ExternalException){input.SelectAll(); input.Focus();}};
                create.Click+=(o,e)=>{
                    if(pair!=null){pair.Dispose();pair=null;refresh();f.Close();return;}
                    pair=new Pairing(r,true,new Invitation()); pair.Start(); refresh();
                };
                join.Click+=(o,e)=>{
                    if(pair==null){
                        try{pair=new Pairing(r,false,new Invitation(input.Text));pair.Start();refresh();}
                        catch(FormatException){note.Text="Bitte den vollständigen 24-stelligen Einladungscode einfügen.";return;}
                    }
                    f.Close();
                };
                refresh();
                f.ShowDialog(this);
            }
        }

        private void Box(Graphics g,Color c,float x,float y,float w,float h)
        { using(var b=new SolidBrush(c)) g.FillRectangle(b,x,y,w,h); }
        private void TextAt(Graphics g,string value,float x,float y,float w,float sz,Color c,bool bold=false,bool right=false)
        {
            using(var f=new Font("Segoe UI",sz,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
            using(var b=new SolidBrush(c))
            using(var format=new StringFormat(StringFormat.GenericTypographic))
            {
                format.FormatFlags|=StringFormatFlags.NoWrap;
                format.Trimming=StringTrimming.EllipsisCharacter;
                format.Alignment=right?StringAlignment.Far:StringAlignment.Near;
                g.DrawString(value??"",f,b,new RectangleF(x,y,w,sz*1.65f),format);
            }
        }
        private static string Val(long n) { return n<0?"–":n.ToString(); }
        private static string Bps(long n) { return n<0?"–":(n*8.0/1000000).ToString("0.00"); }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g=e.Graphics;
            g.ScaleTransform(scale,scale);
            g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            float w=ClientSize.Width/scale, h=ClientSize.Height/scale;
            lock (r.Data)
            {
                var history=r.Data;
                var s=history.Rows.LastOrDefault();
                TextAt(g,"Factorio",22,12,120,23,white,true);
                TextAt(g,"/   Verbindung",121,18,172,16,muted);
                TextAt(g,r.Failure!=""?r.Failure:(r.State==""?"Messung startet …":r.State+"   ·   "+r.Network),23,42,w-560,13,r.Failure!=""?red:mint);
                Box(g,line,22,70,w-44,1);
                var t=s!=null && s.Specific ? s.Traffic : null;
                string[] labels={"EMPFANGSPAUSEN ≥ 150 MS","GRÖSSTER ABSTAND","UDP IN / OUT  ·  0,5 S","MARKIERUNGEN"};
                string[] values={history.Valid>0 ? history.RxGaps.ToString() : "–", history.MaxGap>0?history.MaxGap+" ms":"–",
                    s==null?"–":t!=null?t.Received+" / "+t.Sent:Val(s.Rx)+" / "+Val(s.Tx),history.Marks.ToString()};
                for(int i=0;i<4;i++)
                {
                    float col=(w-44)/4;
                    float x=22+col*i;
                    if (i>0) Box(g,line,x-9,88,1,45);
                    TextAt(g,labels[i],x,83,col-13,12,muted,true);
                    TextAt(g,values[i],x,101,col-13,25,i==0 && history.RxGaps>0?amber:white,true);
                    if (i==2) TextAt(g,t!=null?(t.ViaSteam?"Steam":"Factorio"):"PC gesamt",x+col-103,112,84,12,t!=null?mint:muted,false,true);
                }
                float plotHeight=Math.Max(155,h-484);
                Box(g,surface,22,148,w-44,plotHeight);
                TextAt(g,"Letzte 60 Sekunden",37,159,230,15,white,true);
                TextAt(g,(s==null?"":s.Time.ToString("HH:mm:ss")+"    ·    ")+r.Link.State+"    ·    etwa 3 s verzögert",258,160,w-297,13,muted,false,true);
                Plot(g,w,185,plotHeight-60,history);
                float y=148+plotHeight;
                string pc=s==null?"Erfassung läuft an …":
                    "CPU    Spiel " + Val(s.Cpu) + " %    PC " + Val(s.SystemCpu) + " %       ·       Adapter   ↓ " + Bps(s.Down) +
                    "   ↑ " + Bps(s.Up) + " Mbit/s       ·       UDP-Fehler am PC  " + history.PcErrors + "       ·       Adapterfehler  " + history.NicErrors;
                TextAt(g,pc,24,y+9,w-45,13,muted);
                y+=39;
                Box(g,C(0x283039),22,y,w-44,37);
                Box(g,amber,22,y,3,37);
                string hint=!hotkey?"Hotkey belegt. Hänger mit dem Knopf oben markieren.":
                    "Beim Hänger Strg+Shift+F8 drücken. Der Monitor vergleicht 4 Sekunden davor und 2 danach.";
                TextAt(g,history.LastMark==""?hint:history.LastMark,35,y+9,w-69,14,amber,true);
                y+=50;
                TextAt(g,"Ereignisse",23,y,180,15,white,true);
                TextAt(g,"Ping-Reihenfolge    Router  /  Cloudflare  /  Google     ·     !  Timeout",215,y+1,w-239,12,muted,false,true);
                var notes=history.Notes.OrderByDescending(n=>n.Ms).Take(3).ToArray();
                if (notes.Length==0) TextAt(g,"Bisher keine Markierungen oder Auffälligkeiten.",24,y+25,w-48,14,muted);
                for (int i=0;i<notes.Length;i++) TextAt(g,notes[i].Display,24,y+24+i*20,w-48,13,notes[i].Mark?amber:white);
                y+=92;
                Box(g,line,22,y,w-44,1);
                TextAt(g,"Kartenübertragung",23,y+9,245,15,white,true);
                TextAt(g,"Jeweils bis zu zwei letzte Downloads aus dem Log",265,y+11,w-290,12,muted,false,true);
                TextAt(g,"Aktuell",24,y+34,114,13,mint,true);
                TextAt(g,r.Current,139,y+34,w-165,13,white);
                TextAt(g,"Davor",24,y+54,114,13,muted,true);
                TextAt(g,r.Previous,139,y+54,w-165,13,white);
                TextAt(g,r.LogInfo,24,y+77,w-48,13,muted);
                Box(g,line,22,h-56,w-44,1);
                TextAt(g,pair==null?"Lokale Messung":(pair.Master?"Master   ·   ":"Mitspieler   ·   ")+pair.State,23,h-47,w-220,14,pair==null?white:mint,true);
                TextAt(g,pair==null?"Für den gemeinsamen Vergleich beide PCs per Einladungscode verbinden.":
                    pair.Master?(pair.Comparison==""?"Vergleich startet nach der ersten gemeinsamen Messung.":pair.Comparison):
                    "Freigabe an den Master aktiv   ·   Zum Beenden Sitzung trennen",23,h-25,w-220,12,muted);
            }
        }
        private void Plot(Graphics g,float w,float top,float height,History data)
        {
            float left=166, right=w-217;
            long end=data.Rows.Count==0?Clock.Ms:data.Rows.Last().Ms+500;
            long start=end-60000;
            var rows=data.Rows.Where(a=>a.Ms>=start).ToList();
            Func<long,float> pos=ms=>left+(right-left)*(ms-start)/60000f;
            float rowHeight=height/5f;
            for (int k=0;k<=6;k++)
            {
                float x=pos(start+k*10000);
                Box(g,line,x,top,1,height);
                TextAt(g,k==6?"0 s":"−"+(60-k*10)+" s",x-14,top+height+3,52,11,muted);
            }
            int topGame=Math.Max(250,rows.Where(a=>a.Specific).Select(a=>Math.Max(a.Traffic.GapIn,a.Traffic.GapOut)).DefaultIfEmpty().Max());
            int topPing=Math.Max(50,rows.SelectMany(a=>a.Pings).DefaultIfEmpty().Max());
            string[] names={"Empfang","Senden","Router","Cloudflare","Google"};
            for (int i=0;i<5;i++)
            {
                float y=top+i*rowHeight, baseline=y+rowHeight-4;
                int max=i<2?topGame:topPing;
                Color color=i==0?amber:i==1?mint:blue;
                TextAt(g,names[i],37,y+rowHeight/2-9,92,13,white,true);
                TextAt(g,max.ToString(),110,y+2,49,11,muted,false,true);
                Box(g,line,left,baseline,right-left,1);
                PointF? previous=null;
                int last=-2;
                long prevMs=0;
                using (var pen=new Pen(color,1.8f))
                {
                    foreach (var s in rows)
                    {
                        last=i<2?(s.Specific?(i==0?s.Traffic.GapIn:s.Traffic.GapOut):-2):s.Pings[i-2];
                        float x=pos(s.Ms+250);
                        if (last<0)
                        {
                            if (last==-1) TextAt(g,"!",x-3,y+1,12,14,red,true);
                            previous=null; continue;
                        }
                        float z=baseline-(rowHeight-10)*last/max;
                        var p=new PointF(x,z);
                        if (previous.HasValue && s.Ms-prevMs<=600) g.DrawLine(pen,previous.Value,p);
                        else Box(g,color,x-1,z-1,2,2);
                        previous=p; prevMs=s.Ms;
                    }
                }
                string label=last>=0 ? last+" ms" : last==-1?"Timeout":"–";
                TextAt(g,label,right+13,y+rowHeight/2-10,81,14,last==-1?red:color,true);
                var stats=i>=2?data.Stats[i-2]:null;
                string detail=i<2?"Abstand":stats.Count==0?"keine Daten":"P95  "+stats.Quantile(.95)+" ms";
                TextAt(g,detail,right+88,y+rowHeight/2-9,w-right-119,12,muted);
            }
            if (!rows.Any(a=>a.Specific))
                TextAt(g,r.Link.Started?"Warte auf zugeordnete UDP-Ereignisse …":"Für Spielabstände oben Spiel-UDP aktivieren.",left+12,top+rowHeight-13,right-left-16,13,muted);
            foreach (var m in data.Notes.Where(x=>x.Mark && x.Ms>=start && x.Ms<=end))
            {
                float x=pos(m.Ms);
                using (var p=new Pen(amber,1.6f){DashStyle=DashStyle.Dash}) g.DrawLine(p,x,top,x,top+height);
                Box(g,amber,x-3,top,6,6);
            }
        }
    }
}
