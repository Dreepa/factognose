using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Fabrik
{
    internal sealed class PingStats
    {
        private readonly int[] hist = new int[2001];
        public int Count, Timeout, Missing, Max;
        public void Add(int v)
        {
            if (v == -1) { Timeout++; return; }
            if (v < 0) { Missing++; return; }
            Count++;
            hist[Math.Min(v,hist.Length-1)]++;
            Max=Math.Max(Max,v);
        }
        public int Quantile(double q)
        {
            if (Count==0) return -1;
            int k=(int)Math.Ceiling(q*Count);
            for (int i=0;i<hist.Length;i++) if ((k-=hist[i])<=0) return i;
            return Max;
        }
        public string Describe()
        {
            return (Count>0 ? "Median " + Quantile(.5) + " ms, P95 " + Quantile(.95) + " ms, Spitze " + Max + " ms" : "keine Antwort")
                + "   |   " + Count + " Antworten, " + Timeout + " Timeouts, " + Missing + " ohne Wert";
        }
    }

    internal sealed class Note
    {
        public long Ms;
        public string Text;
        public bool Mark;
        public string Display { get { return Clock.Local(Ms).ToString("HH:mm:ss.fff") + "    " + Text; } }
    }

    internal sealed class History
    {
        public static readonly string[] Names={"Router", "Cloudflare", "Google"};
        public readonly List<Sample> Rows = new List<Sample>();
        public readonly List<Note> Notes = new List<Note>();
        public readonly List<Note> Markers = new List<Note>();
        public readonly PingStats[] Stats={new PingStats(),new PingStats(),new PingStats()};
        public int Marks, RxGaps, TxGaps, Valid, Total, Unknown, MaxGap, PcErrors, NicErrors;
        public string LastMark = "";
        public Action<Note> OnNote;
        private long lastPing, lastErrors, lastLog;
        public void Notify(long ms, string text, bool mark=false)
        {
            var n = new Note { Ms=ms, Text=text, Mark=mark };
            Notes.Add(n);
            if (Notes.Count>200) Notes.RemoveAt(0);
            if (mark)
            {
                Markers.Add(n);
                Marks++;
                LastMark="Markierung " + Marks + " · werte Zeitfenster aus …";
            }
            OnNote?.Invoke(n);
        }
        public static string DescribeWindow(List<Sample> window)
        {
            if (window.Count == 0) return "Noch keine Messwerte";
            var exact=window.Where(s=>s.Specific).ToList();
            var worst=exact.OrderByDescending(s=>s.Traffic.GapIn).FirstOrDefault();
            string text = "Spiel-UDP nicht verfügbar";
            if (worst!=null)
                text = worst.Traffic.Label + " · Empfang " + worst.Traffic.GapIn + " ms (" + worst.Traffic.SentInGap + " gesendet), Senden "
                    + exact.Max(s=>s.Traffic.GapOut) + " ms" + (exact.Count!=window.Count ? " · lückenhaft" : "");
            string[] ping = new string[3];
            for (int i=0;i<3;i++)
            {
                var values=window.Select(s=>s.Pings[i]).ToArray();
                ping[i]=(values.Max()>=0 ? values.Max()+"":"–") + (values.Contains(-1) ? "!" : "");
            }
            return text + "   |   Ping max. " + string.Join(" / ",ping) + " ms" +
                (window.Any(s=>s.Errors>0 || s.NicDrops>0) ? "   |   PC-Netzfehler" : "") +
                (window.Any(s=>s.Interval>800 || s.Uncertain) ? "   |   Messlücke" : "");
        }
        public void Add(Sample s)
        {
            Rows.Add(s);
            while (Rows.Count>360) Rows.RemoveAt(0);
            Total++;
            for(int i=0;i<3;i++) Stats[i].Add(s.Pings[i]);
            if (s.Errors>0) PcErrors+=(int)s.Errors;
            if (s.NicDrops>0) NicErrors+=(int)s.NicDrops;
            if (s.Uncertain) Unknown++;
            if (s.Specific && s.InGame)
            {
                Valid++;
                var t=s.Traffic;
                if (s.Interval<=800 && Rows.Count>=5 &&
                    Rows.Skip(Rows.Count-5).All(x=>x.InGame && x.Pid==s.Pid && x.Specific && x.Interval<=800 && x.Traffic.ViaSteam==t.ViaSteam) &&
                    Rows.Skip(Rows.Count-5).Take(4).Sum(x=>x.Traffic.Received)>=20 &&
                    Rows.Skip(Rows.Count-5).Take(4).Sum(x=>x.Traffic.Sent)>=20)
                {
                    MaxGap=Math.Max(MaxGap,t.GapIn);
                    if (t.GapOut>=150) TxGaps++;
                    if (t.GapIn>=150) RxGaps++;
                    if (t.GapIn>=150 || t.GapOut>=150)
                        Notify(s.Ms,t.Label + " · Empfangsabstand " + t.GapIn + " ms, dabei " + t.SentInGap
                            + " gesendet · Sendeabstand " + t.GapOut + " ms");
                }
            }
            if ((s.Errors>0 || s.NicDrops>0) && s.Ms-lastErrors>2500)
            {
                Notify(s.Ms,"Windows meldet UDP-Fehler oder verworfene Pakete am Adapter");
                lastErrors=s.Ms;
            }
            if (s.Interval>800) Notify(s.Ms,"Abtastung verzögert · " + s.Interval + " ms");
            if (s.Ms-lastPing>2500)
            {
                var flags=new List<string>();
                for(int i=0;i<3;i++)
                {
                    int v=s.Pings[i];
                    int p=Stats[i].Quantile(.5);
                    if (v==-1 && Stats[i].Count>0) flags.Add(Names[i]+" Timeout");
                    else if (v>=Math.Max(i==0?50:90,3*p)) flags.Add(Names[i]+" "+v+" ms");
                }
                if (flags.Count>0) { Notify(s.Ms,string.Join(" · ",flags)); lastPing=s.Ms; }
            }
            foreach (var note in s.Notes)
            {
                if (note.StartsWith("Heartbeat") && s.Ms-lastLog<1500) continue;
                Notify(s.Ms,note);
                if (note.StartsWith("Heartbeat")) lastLog=s.Ms;
            }
            foreach(var m in Markers.Where(m=>s.Ms>=m.Ms+2000).ToArray())
            {
                var win=Rows.Where(x=>x.Ms+500>m.Ms-4000 && x.Ms<=m.Ms+2000).ToList();
                LastMark=Clock.Local(m.Ms).ToString("HH:mm:ss") + "    " + DescribeWindow(win);
                Notify(m.Ms,"Hänger ausgewertet · " + LastMark);
                Markers.Remove(m);
            }
        }
    }

    internal sealed class Archive : IDisposable
    {
        public readonly string Folder;
        private readonly StreamWriter csv, events;
        public readonly string Started=DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss");
        public Archive(string folder)
        {
            Folder=folder;
            Directory.CreateDirectory(Folder);
            csv=Open("Messwerte.csv");
            events=Open("Ereignisse.txt");
            csv.WriteLine("lokal_von;utc_von;intervall_ms;rolle;phase;router_ms;cloudflare_ms;google_ms;prozess_udp_rx;prozess_udp_tx;empfang_max_abstand_ms;gesendet_in_empfangsabstand;senden_max_abstand_ms;etw_unsicher;etw_verspaetet_gesamt;etw_verloren_gesamt;pc_udp_rx;pc_udp_tx;pc_udp_fehler;adapter_fehler_verworfen;download_B_s;upload_B_s;cpu_spiel_prozent;cpu_pc_prozent;heartbeat_spiel;udp_quelle");
        }
        private StreamWriter Open(string name)
        {
            return new StreamWriter(new FileStream(Path.Combine(Folder,name),FileMode.CreateNew,FileAccess.Write,FileShare.ReadWrite),
                new UTF8Encoding(true)) { AutoFlush=true };
        }
        public void Event(Note note) { events.WriteLine(Clock.Local(note.Ms).ToString("yyyy-MM-dd HH:mm:ss.fff") + "    " + note.Text); }
        public void Write(Sample s)
        {
            var t=s.Specific?s.Traffic:null;
            csv.WriteLine(string.Join(";",new object[]{s.Time.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                new DateTime(s.Ms*10000,DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),s.Interval,
                s.Role,s.Phase,s.Pings[0],s.Pings[1],s.Pings[2],t?.Received,t?.Sent,t?.GapIn,t?.SentInGap,t?.GapOut,
                s.Uncertain?1:0,s.Late,s.Lost,s.Rx,s.Tx,s.Errors,s.NicDrops,s.Down,s.Up,s.Cpu,s.SystemCpu,s.Heartbeats,t?.Label}));
        }
        public void Report(History h, Sources src, string sensor)
        {
            var b=new StringBuilder("FACTORIO   /   VERBINDUNGSMESSUNG\r\n");
            b.AppendLine("Beginn " + Started + "    Stand " + DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss"));
            b.AppendLine(src.Network + "   ·   " + sensor + "   ·   " + h.Total + " Intervalle   ·   " + h.Marks + " Markierungen");
            b.AppendLine("\r\nSpiel-UDP im laufenden Spiel");
            b.AppendLine(h.Valid==0 ? "Bisher keine eindeutigen Spiel-UDP-Werte." :
                h.Valid+" gültige Intervalle. Fenster ab 150 ms nach regelmäßigem Verkehr (jeweils größter Abstand je 0,5 s)");
            if (h.Valid>0)
                b.AppendLine("Empfang " + h.RxGaps + "   ·   Senden " + h.TxGaps + "   ·   höchster bewerteter Empfangsabstand " + h.MaxGap + " ms");
            b.AppendLine("Unsichere Intervalle " + h.Unknown + ". PC-weite UDP-Fehler " + h.PcErrors + ". Adapterfehler/Verwerfungen " + h.NicErrors + ".");
            b.AppendLine("\r\nKontrollpings");
            for (int i=0;i<3;i++) b.AppendLine(History.Names[i].PadRight(14)+h.Stats[i].Describe());
            b.AppendLine("\r\nFactorio-Logs beim letzten Einlesen");
            foreach (var log in new[]{src.Current,src.Previous})
            {
                b.AppendLine(log.Summary());
                if (log.Ready) b.AppendLine("Heartbeats außerhalb des Zeitfensters    Download " + log.Stats.Download +
                    "    Spiel " + log.Stats.Game + "    Sonstige " + log.Stats.Other);
            }
            b.AppendLine("\r\nAktuelle Ereignisse (vollständig in Ereignisse.txt)");
            foreach (var n in h.Notes.OrderByDescending(x=>x.Ms).Take(18)) b.AppendLine(n.Display);
            b.AppendLine("\r\nLesehilfe");
            b.AppendLine("Markierungen berücksichtigen vier Sekunden davor und zwei danach. Ping-Reihenfolge Router / Cloudflare / Google. ! bedeutet Timeout.");
            b.AppendLine("Große Empfangsabstände bei fortlaufendem Senden und ruhigen Pings grenzen die Auffälligkeit auf den Spielverkehr ein.");
            b.AppendLine("Mögliche Ursachen bleiben die Verbindung zum Host, dessen Rechner oder die Verarbeitung auf diesem PC.");
            b.AppendLine("Pausen in beiden Richtungen mit CPU-Spitzen oder verzögerter Abtastung auch lokal prüfen. Pings messen eigene Wege.");
            b.AppendLine("Quelle je Zeile in udp_quelle. Steam-UDP umfasst den Steam-Client einschließlich möglichem Nebenverkehr, Factorio-UDP den Spielprozess.");
            b.AppendLine("Zeitabstände belegen keinen Paketverlust. 150 ms ist eine Beobachtungsschwelle, keine Fehlermeldung des Spiels.");
            b.AppendLine("Die Windows-Zähler umfassen alle Anwendungen. Leere Spielspalten bedeuten fehlende oder unsichere Messung.");
            b.AppendLine("Jede Zeile umfasst etwa 500 ms. Ping -1 bedeutet Timeout, -2 kein Messwert. Andere negative Werte sind nicht verfügbar.");
            b.AppendLine("Heartbeat-Meldungen beziehen sich auf das ganze jeweilige Log. Ein Hänger muss keine Logmeldung erzeugen.");
            File.WriteAllText(Path.Combine(Folder,"Bericht.txt"),b.ToString(),new UTF8Encoding(true));
        }
        public void Dispose() { csv.Dispose(); events.Dispose(); }
    }
}
