using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Fabrik
{
    internal sealed class Recorder : IDisposable
    {
        public readonly History Data = new History();
        public readonly SensorLink Link = new SensorLink();
        public readonly string Folder;
        public string Network = "Starte Messung", Current = "", Previous = "", LogInfo = "", State = "";
        public string Failure = "";
        public int Revision;
        private readonly ManualResetEvent stop = new ManualResetEvent(false);
        private readonly Thread worker;
        private Archive archive;
        private uint lost;
        private int late;
        private long uncertainUntil;
        private volatile bool update;
        public Recorder(string folder)
        {
            Folder = folder;
            worker = new Thread(Run) { IsBackground=true, Name="Messung" };
        }
        public void Start() { worker.Start(); }
        private void Save(Action op)
        {
            try { op(); }
            catch (Exception ex) { Failure="Speicherfehler · " + ex.GetType().Name; }
        }
        public void Mark()
        {
            lock(Data)
            {
                Data.Notify(Clock.Ms, "Hänger markiert · Nr. " + (Data.Marks+1),true);
                Revision++;
                update=true;
            }
        }
        private void Commit(Sample s, Sources src)
        {
            s.Complete();
            // Beim Beenden fehlen noch bis zu zwei Sekunden gepufferter Windows-Ereignisse.
            if (Clock.Ms-s.Ms>=2500)
                s.Traffic = Link.Take(s.Ms,s.Pid,s.SteamJoin,out s.Late,out s.Lost);
            if (s.Traffic != null)
            {
                if (s.Late!=late || s.Lost!=lost) uncertainUntil=s.Ms+2500;
                late=s.Late;
                lost=s.Lost;
            }
            s.Uncertain=s.Ms<=uncertainUntil;
            lock (Data)
            {
                Data.Add(s);
                Network=src.Network;
                Current=src.Current.Summary();
                Previous=src.Previous.Summary();
                var log=src.Current.Stats;
                var prev=src.Previous.Stats;
                LogInfo="Heartbeats außerhalb des Zeitfensters    ·    Download " + log.Download +
                    "    /    Spiel " + log.Game + "    /    Sonstige " + log.Other + "       ·       Voriges Log " +
                    prev.Download + "  /  " + prev.Game + "  /  " + prev.Other;
                State=s.Pid==0 ? "Warte auf Factorio" : s.InGame ?
                    (s.Role=="Server" ? "Im Spiel  ·  Host" : "Im Spiel  ·  Client") + (s.SteamJoin ? " via Steam" : "") :
                    (s.Phase=="" ? "Factorio gestartet" : s.Phase);
                Save(()=>archive?.Write(s));
                if (Data.Total%10==1 || update)
                {
                    Save(()=>archive?.Report(Data,src,Link.State));
                    update=false;
                }
                Revision++;
            }
        }
        private void Run()
        {
            try
            {
                Save(()=>archive=new Archive(Folder));
                lock (Data)
                {
                    Data.OnNote = n => { Save(()=>archive?.Event(n)); update=true; };
                    foreach (var n in Data.Notes) Save(()=>archive?.Event(n));
                }
                using (var src=new Sources())
                {
                    var q = new Queue<Sample>();
                    long next=Clock.Round(Clock.Ms)+500;
                    Sample previous=null;
                    while (!stop.WaitOne(0))
                    {
                        long now=Clock.Ms;
                        if (next-now>3000 || now-next>1000)
                        {
                            lock (Data) Data.Notify(now,"Zeitversatz oder Standby · Messung neu ausgerichtet");
                            next=Clock.Round(now)+500;
                            previous=null;
                        }
                        if (now<next) { stop.WaitOne((int)Math.Min(500,next-now)); continue; }
                        Sample end=src.Measure(next,true);
                        Link.Observe(end);
                        if (previous!=null)
                        {
                            var jobs=end.Jobs;
                            int pid=end.Pid;
                            end.Jobs=previous.Jobs;
                            end.Ms=next-500;
                            if (previous.Pid!=end.Pid) end.Pid=0;
                            q.Enqueue(end);
                            previous=new Sample { Jobs=jobs, Pid=pid };
                        }
                        else previous=end;
                        next+=500;
                        while (q.Count>0 && q.Peek().Ms<=now-3500) Commit(q.Dequeue(),src);
                    }
                    // Die letzten Proben sichern, auch wenn Windows die UDP-Ereignisse noch puffert.
                    while (q.Count>0) Commit(q.Dequeue(),src);
                    lock (Data) Save(()=>archive?.Report(Data,src,Link.State));
                }
            }
            catch (Exception e) { lock(Data) { Failure="Messung beendet · " + e.GetType().Name; Revision++; } }
            finally
            {
                lock(Data)
                {
                    Data.OnNote=null;
                    Save(()=>archive?.Dispose());
                }
            }
        }
        public void Dispose()
        {
            stop.Set();
            if (worker.IsAlive) worker.Join(3500);
            Link.Dispose();
        }
    }

    internal static class Program
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
        [STAThread] public static void Main(string[] args)
        {
            if (!Updates.Launch()) return;
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool mine;
            using (var mutex = new Mutex(true,@"Local\FactorioMonitor-Fabrik-2026",out mine))
            {
                if (!mine) { MessageBox.Show("Der Factorio-Monitor läuft bereits.","Factorio-Monitor"); return; }
                var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"FactorioMonitor","Messungen");
                var folder=Path.Combine(root,DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff"));
                using (var recorder=new Recorder(folder))
                using (var window=new Dashboard(recorder,true))
                {
                    if(args.Contains("--update-offline"))window.Text+="   ·   Update nicht verfügbar";
                    if(args.Contains("--update-installed"))window.Text+="   ·   Aktualisiert";
                    EventHandler end=(o,e)=>recorder.Link.Trace.Dispose();
                    AppDomain.CurrentDomain.ProcessExit+=end;
                    try { Application.Run(window); }
                    finally { AppDomain.CurrentDomain.ProcessExit-=end; }
                }
            }
        }
    }
}
