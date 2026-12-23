using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Fabrik
{
    internal static class MonitorTests
    {
        private static void Check(bool ok,string name)
        {
            if (!ok) throw new Exception(name);
            Console.WriteLine("OK " + name);
        }
        public static void LogCheck()
        {
            var a=new LogStats();
            string transition="  2.150 Info ClientMultiplayerManager.cpp:610: UpdateTick(23) changing state from(Old) to(";
            string warn="  2.155 Info UnparsedNetworkMessage.cpp:92: Invalid packet (type ServerToClientHeartbeat) received from STEAM ID:({1}): heartbeat sequence number (44) outside latency window [50, 1250)";
            Check(a.Feed(transition+"ConnectedDownloadingMap)")=="state","LogCheck state");
            Check(a.Feed(warn)=="heartbeat","LogCheck heartbeat");
            Check(a.Feed("   4.231 Info UnparsedNetworkMessage.cpp:103: Message data: 05 09 02")==null,"LogCheck data");
            Check(a.Feed("   5.005 Finished download (70 s, 13.3 MB, 188 kB/s)")=="transfer","LogCheck transfer");
            a.Feed(transition+"InGame)"); a.Feed(warn);
            a.Feed(transition+"WaitingForDisconnectConfirmation)"); a.Feed(warn);
            Check(a.Download==1 && a.Game==1 && a.Other==1 && a.Role=="Client" && a.Phase=="WaitingForDisconnectConfirmation"
                && a.Transfers.SequenceEqual(new[]{"70 s, 13.3 MB, 188 kB/s"}),"LogCheck 1/1/1, role, phase, speed");
            a.Feed(" 124.333 Info ServerMultiplayerManager.cpp:810: updateTick(3) changing state from(Starting) to(InGame)");
            Check(a.Role=="Server" && a.Phase=="InGame" && a.Feed(null)==null,"LogCheck server");
            foreach (var which in new[]{"current","previous"})
            {
                var file=Path.Combine(GameLog.Folder,"factorio-"+which+".log");
                if (!File.Exists(file)) continue;
                var log=new GameLog(which);
                log.Refresh(null);
                log.Refresh(n=>{throw new Exception("replay "+n);});
                int map=0,game=0,other=0;
                var transfers=new List<string>();
                string phase="",role="";
                using(var input = new StreamReader(new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)))
                while (!input.EndOfStream)
                {
                    var l=input.ReadLine();
                    if (l.Contains("MultiplayerManager.cpp") && l.Contains("changing state from("))
                    {
                        phase=l.Substring(l.LastIndexOf('(')+1).TrimEnd(')');
                        role=l.Contains("ClientMultiplayerManager")?"Client":"Server";
                    }
                    if (l.Contains("Heartbeat)") && l.Contains("outside latency window"))
                    {
                        if (phase=="ConnectedDownloadingMap") map++;
                        else if (phase=="InGame") game++;
                        else other++;
                    }
                    int i=l.IndexOf("Finished download (",StringComparison.Ordinal);
                    if (i>=0) transfers.Add(l.Substring(i+19).TrimEnd(')'));
                }
                var x=log.Stats;
                Console.WriteLine("Read "+which+" "+log.Summary()+" "+x.Download+"/"+x.Game+"/"+x.Other+" "+x.Role+" "+x.Phase);
                Check(log.Ready && x.Download==map && x.Game==game && x.Other==other && x.Phase==phase
                    && x.Role==role && x.Transfers.SequenceEqual(transfers), "LogCheck real " + which + " expected " + map+"/"+game+"/"+other);
            }
        }
        private static void SessionCheck()
        {
            var session = new SteamSession();

            session.Feed(" Joining game STEAM ID:({1})", "Client", "InGame", false);
            Check(session.ViaSteam, "SteamSessionClientSteam");

            session.Feed(" Joining game 1.2.3.4", "Client", "InGame", false);
            Check(!session.ViaSteam, "SteamSessionClientDirect");

            session = new SteamSession();
            session.Feed(" Joining game STEAM ID:({1})", "Client", "InGame", false);
            session.Feed(string.Empty, "Client", "InGameSavingMap", true);
            Check(session.ViaSteam, "SteamSessionClientKeepsThroughSaving");

            session.Feed(string.Empty, "Client", "InGame", true);
            Check(session.ViaSteam, "SteamSessionClientKeepsThroughInGame");

            session.Feed(string.Empty, "Client", "Disconnected", true);
            Check(!session.ViaSteam, "SteamSessionClientDisconnectedResets");

            session = new SteamSession();
            session.Feed(" 360.649 Info ServerRouter.cpp:467: Replying to connectionRequest for address(STEAM ID:({1})).", "Server", "InGame", false);
            Check(session.ViaSteam, "SteamSessionHostSteamPeer");

            session.Feed(string.Empty, "Server", "InGameSavingMap", true);
            Check(session.ViaSteam, "SteamSessionHostKeepsThroughSaving");

            session.Feed(string.Empty, "Server", "InGame", true);
            Check(session.ViaSteam, "SteamSessionHostKeepsThroughInGame");

            session.Feed(string.Empty, "Server", "CreatingGame", true);
            Check(!session.ViaSteam, "SteamSessionHostCreatingGameClears");

            session.Feed(" 360.649 Info ServerRouter.cpp:467: Replying to connectionRequest for address(STEAM ID:({1})).", "Server", "InGame", false);
            Check(session.ViaSteam, "SteamSessionHostSteamPeerAfterCreatingGame");

            session.Feed(string.Empty, "Server", "PreparedToHostGame", true);
            Check(!session.ViaSteam, "SteamSessionHostPreparedToHostGameClears");

            session = new SteamSession();
            session.Feed(" 360.649 Info ServerRouter.cpp:467: Replying to connectionRequest for address 1.2.3.4:34197", "Server", "InGame", false);
            Check(!session.ViaSteam, "SteamSessionHostDirectPeer");

            session = new SteamSession();
            session.Feed(" 360.649 Info ServerRouter.cpp:467: Replying to connectionRequest for address(STEAM ID:({1})).", "Server", "InGame", false);
            session.Feed(string.Empty, "Server", "Disconnected", true);
            Check(!session.ViaSteam, "SteamSessionHostDisconnectedResets");

            session.Feed(" 360.649 Info ServerRouter.cpp:467: Replying to connectionRequest for address 1.2.3.4:34197", "Server", "InGame", false);
            Check(!session.ViaSteam, "SteamSessionHostDirectAfterDisconnectNoStaleSteam");

            session.Feed(string.Empty, "Server", "Closed", true);
            Check(!session.ViaSteam, "SteamSessionHostClosedResets");

            session = new SteamSession();
            session.Feed(" 360.649 Info ServerRouter.cpp:467: Replying to connectionRequest for address(STEAM ID:({1})).", "Server", "InGame", false);
            session.Feed(" Joining game 1.2.3.4", "Client", "InGame", false);
            Check(!session.ViaSteam, "SteamSessionHostToClientDirectSwitch");

            session = new SteamSession();
            session.Feed(" Joining game STEAM ID:({1})", "Client", "InGame", false);
            session.Feed(" 360.649 Info ServerRouter.cpp:467: Replying to connectionRequest for address 1.2.3.4:34197", "Server", "InGame", false);
            Check(!session.ViaSteam, "SteamSessionClientToHostDirectSwitch");
        }
        private static void CounterCheck()
        {
            var steam=new TrafficSlice { ViaSteam=true, Available=true };
            var direct=new TrafficSlice { Available=true };
            Check(SensorLink.Choose(true,direct,steam)==steam && SensorLink.Choose(false,direct,steam)==direct,"Steam join and direct process separation");
            steam.Available=false;
            Check(SensorLink.Choose(true,direct,steam)==direct,"Steam unavailable falls back to game process");
            var c=new TrafficCounter();
            c.Watch(25);
            c.Add(1,1111,true);
            c.Add(25,1391,true);
            c.Add(25,1001,true);
            c.Add(25,1050,false);
            c.Add(25,1100,false);
            c.Add(25,1500,true);
            var t=c.Read(25,1000,1500);
            Check(t.Available && t.Received==2 && t.Sent==2 && t.GapIn==390 && t.GapOut==50 && t.SentInGap==2,
                "time ordering, PID isolation, sends during 390 ms receive gap");
            c.Add(25,1121,true);
            t=c.Read(25,1500,2000);
            Check(t.Received==1 && t.GapIn==109 && c.Late==1,"boundary, late and inter-sample gap");
            c.Watch(26); t=c.Read(26,2000,2500);
            Check(!t.Available && t.GapIn==0,"process restart");
            Check(Marshal.SizeOf(typeof(GameTraffic).GetNestedType("LogFile",System.Reflection.BindingFlags.NonPublic))==448,
                "ETW x64 structure");
        }
        private static void SampleCheck(History h)
        {
            long start = Clock.Round(Clock.Ms)-60000;
            for (int i=0;i<120;i++)
            {
                int gap=i==100?535:i==92?318:i==78?256:38+i%13;
                var s=new Sample { Ms=start+i*500, Phase="InGame", Role="Client", Pid=123, Interval=500, Cpu=7,SystemCpu=22,
                    Pings=new[]{i%4,14+i%3,15+i%5}, Up=31000, Down=71200, Uncertain=i==78,
                    Traffic=new TrafficSlice { Received=25,Sent=30,Available=true,GapIn=gap,SentInGap=gap/17,GapOut=26+i%7 } };
                if (i==101) h.Notify(s.Ms,"Hänger markiert · Nr. 1",true);
                if (i==66) s.Pings[2]=-1;
                if (i==45) s.Pings[2]=-2;
                h.Add(s);
            }
            Check(h.RxGaps==2 && h.TxGaps==0 && h.MaxGap==535 && h.Unknown==1,"direction and uncertain samples");
            Check(h.Markers.Count==0 && h.LastMark.Contains("535 ms") && h.LastMark.Contains("31 gesendet"),"marked window");
            Check(h.Stats[2].Count==118 && h.Stats[2].Timeout==1 && h.Stats[2].Missing==1 && h.Stats[0].Quantile(.95)==3,
                "ping distributions and missing values");
        }
        private static void Preview()
        {
            using (var r=new Recorder("unused"))
            using (var ui=new Dashboard(r,false,true))
            {
                SampleCheck(r.Data);
                r.State="Im Spiel  ·  Client via Steam";
                r.Network="Ethernet";
                r.Link.State="Factorio-UDP aktiv";
                r.Current="2026-01-02    70 s, 13.3 MB, 188 kB/s   /   122 s, 13.3 MB, 109 kB/s";
                r.Previous="2026-01-01    3 s, 10.7 MB, 2.9 MB/s";
                r.LogInfo="Heartbeats außerhalb des Zeitfensters    ·    Download 341    /    Spiel 0    /    Sonstige 6       ·       Voriges Log 1  /  0  /  0";
                ui.ShowInTaskbar=false;
                ui.StartPosition=FormStartPosition.Manual;
                ui.Location=new Point(-16000,-16000);
                ui.Show();
                Application.DoEvents();
                Check(ui.Controls.OfType<Button>().All(x=>x.Visible && x.Left>=0 && x.Right<=ui.ClientSize.Width),"dashboard controls");
                using (var image=new Bitmap(ui.Width,ui.Height))
                {
                    ui.DrawToBitmap(image,new Rectangle(0,0,ui.Width,ui.Height));
                    image.Save("Vorschau-Testdaten.png");
                }
            }
        }
        private static void LoopCheck(string ownSession)
        {
            string folder=Path.Combine(Environment.CurrentDirectory,"tests","run-"+DateTime.Now.ToString("HHmmssfff"));
            using(var recorder=new Recorder(folder))
            {
                if (ownSession!=null) recorder.Link.Trace.Attach(ownSession);
                recorder.Start();
                Thread.Sleep(2600);
                recorder.Mark();
                Thread.Sleep(5700);
                Check(recorder.Failure=="" && recorder.Data.Total>=6,"live worker " + recorder.Failure);
            }
            var lines=File.ReadAllLines(Path.Combine(folder,"Messwerte.csv"));
            Check(lines.Length>=11 && lines.All(l=>l.Split(';').Length==26),"csv schema and flush");
            if (ownSession!=null)
                Check(lines.Count(l=>l.EndsWith(";Steam-UDP"))>=4,"real Steam join with measured UDP intervals");
            string events=File.ReadAllText(Path.Combine(folder,"Ereignisse.txt"));
            Check(events.Contains("Hänger ausgewertet") && events.Contains("Hänger markiert"),"mark and report recorded");
            var report=File.ReadAllText(Path.Combine(folder,"Bericht.txt"));
            Check(!report.Contains("STEAM ID") && !report.Contains("Message data:") && !report.Contains(Environment.UserName+"\\"),
                "no raw IDs, packets or profile paths");
            Console.WriteLine(lines[lines.Length-4]);
        }
        private static void SecureLinkCheck()
        {
            var a=new Invitation();
            var b=new Invitation(a.Code);
            byte[] data={42,2,7};
            var wire=a.Seal(data);
            Check(a.Room==b.Room && b.Open(wire,wire.Length).SequenceEqual(data),"encrypted invitation roundtrip");
            wire[5]^=1;
            bool failed=false;
            try { b.Open(wire,wire.Length); } catch(System.Security.Cryptography.CryptographicException){failed=true;}
            Check(failed,"modified data rejected");
            try{Updates.Verify("2.0.0.0 abc AA==",null);throw new Exception("unsigned");}
            catch(System.Security.Cryptography.CryptographicException){Check(true,"invalid update rejected");}
        }
        private static void RelayTest(bool master)
        {
            string dir=Path.Combine("tests","run-pair-"+Guid.NewGuid().ToString("N"));
            using(var recorder=new Recorder(dir))
            using(var session=new Pairing(recorder,master,new Invitation(Console.ReadLine())))
            {
                session.Start();
                for(int i=1;i<=38;i++){
                    long t=Clock.Round(Clock.Ms);
                    lock(recorder.Data){
                        if(i==6)recorder.Data.Notify(t,"Hänger markiert",true);
                        recorder.Data.Add(new Sample{ Ms=t,Phase="InGame",Role=master?"Client":"Server",Pid=1,Interval=500,
                            Traffic=new TrafficSlice{Available=true,ViaSteam=true,Sent=30,Received=31,GapIn=177,GapOut=18}});
                    }
                    if(i%8==0)Console.WriteLine(session.State+" "+session.Comparison);
                    Thread.Sleep(500);
                }
                if(master){
                    Console.WriteLine(dir);
                    var csv=File.ReadAllLines(Directory.GetFiles(dir,"Vergleich-*.csv").Single());
                    Check(csv.Length>10 && csv.All(l=>l.Split(';').Length==40),"paired CSV schema");
                    Check(csv.Skip(1).Any(l=>l.Split(';')[20]=="1" && l.Split(';')[4]=="2" && l.Split(';')[22]=="1"),"received host mark on client master");
                    Check(session.Comparison.Contains("177 ms"),"live comparison on master");
                    Check(File.ReadAllText(Directory.GetFiles(dir,"Vergleich-*.txt").Single()).Contains("Host sendet 18 ms, Client empfängt 177 ms"),"paired event report");
                }else Check(session.State.StartsWith("Verbunden"),"guest connected");
            }
        }
        [STAThread] public static void Main(string[] args)
        {
            try
            {
                if(args.Contains("--relay-master")||args.Contains("--relay-guest")){RelayTest(args.Contains("--relay-master"));return;}
                if(args.Contains("--signed")){
                    var manifest=File.ReadAllText("release/update.txt");
                    var bytes=File.ReadAllBytes("release/FactorioMonitor.exe");
                    Check(Updates.Verify(manifest,bytes)==Updates.Current,"signed release");
                    bytes[bytes.Length-1]^=1;
                    try{Updates.Verify(manifest,bytes);throw new Exception("altered file");}
                    catch(System.Security.Cryptography.CryptographicException){Check(true,"modified EXE rejected");}
                    return;
                }
                if(args.Contains("--download")){
                    var bytes=Updates.Fetch(new Version(1,0,0,0));
                    Check(bytes!=null && File.ReadAllBytes("dist/FactorioMonitor.exe").SequenceEqual(bytes),"signed GitHub download");
                    Check(Updates.Fetch(Updates.Current)==null,"no reinstall");
                    return;
                }
                if(args.Contains("--replace")){
                    string self=Application.ExecutablePath;
                    if(!Path.GetFileName(self).StartsWith("UpdateTest-"))throw new Exception("copy only");
                    var content=File.ReadAllBytes("dist/FactorioMonitor.exe");
                    Updates.Replace(self,content);
                    Check(File.ReadAllBytes(self).SequenceEqual(content),"portable executable replaced during runtime");
                    return;
                }
                SecureLinkCheck();
                if (!args.Contains("--contract-only")) LogCheck();
                SessionCheck();
                CounterCheck();
                SampleCheck(new History());
                if (args.Contains("--preview")) Preview();
                if (args.Contains("--live")) LoopCheck(args.FirstOrDefault(x=>x.StartsWith("FactorioMonitor-")));
            }
            catch(Exception e) { Console.WriteLine("FAIL "+e); Environment.ExitCode=1; }
        }
    }
}
