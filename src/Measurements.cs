using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace Fabrik
{
    internal sealed class GameLog
    {
        public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Factorio");
        private readonly string path;
        private long offset;
        private string header = "";
        public LogStats Stats = new LogStats();
        public bool Ready;
        private SteamSession session = new SteamSession();
        public bool Steam { get { return session.ViaSteam; } }
        public string Date = "";
        public GameLog(string which) { path = Path.Combine(Folder, "factorio-" + which + ".log"); }
        public void Refresh(Action<string> notify)
        {
            Ready = false;
            try
            {
                using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (f.Length == 0) return;
                    var first = new byte[80];
                    string key = Encoding.ASCII.GetString(first, 0, f.Read(first, 0, first.Length)).Split('\n')[0];
                    bool reset = key != header || f.Length < offset;
                    if (reset)
                    {
                        Stats = new LogStats();
                        header = key;
                        offset = 0;
                        session = new SteamSession();
                        var date = System.Text.RegularExpressions.Regex.Match(key, @"\d{4}-\d\d-\d\d");
                        Date = date.Success ? date.Value : "";
                    }
                    Ready = true;
                    if (f.Length == offset) return;
                    f.Position = offset;
                    var buf = new byte[16384];
                    var line = new List<byte>(512);
                    long completed = offset;
                    int count;
                    while ((count = f.Read(buf, 0, buf.Length)) > 0)
                    {
                        for (int i=0; i<count; i++)
                        {
                            if (buf[i] != 10)
                            {
                                if (line.Count < 8192) line.Add(buf[i]);
                                continue;
                            }
                            var str = Encoding.UTF8.GetString(line.ToArray()).TrimEnd('\r');
                            line.Clear();
                            completed = f.Position - count + i + 1;
                            string kind = Stats.Feed(str);
                            session.Feed(str,Stats.Role,Stats.Phase,kind=="state");
                            if (notify == null || reset) continue;
                            if (kind == "state" && Stats.Phase == "InGame") notify("Factorio im Spiel");
                            if (kind == "transfer") notify("Karte geladen · " + Stats.Transfers[Stats.Transfers.Count - 1]);
                            if (kind == "heartbeat" && Stats.Phase == "InGame") notify("Heartbeat außerhalb des Zeitfensters");
                        }
                    }
                    offset = completed;
                }
            }
            catch (IOException) { Ready = false; }
            catch (UnauthorizedAccessException) { Ready = false; }
        }
        public string Summary()
        {
            if (!Ready) return "Keine lesbare Logdatei";
            var a = Stats.Transfers;
            var transfers = a.Count == 0 ? "kein Kartendownload" : a[a.Count-1];
            if (a.Count > 1) transfers = a[a.Count-2] + "   /   " + transfers;
            return Date + "    " + transfers;
        }
    }

    internal sealed class Sample
    {
        public long Ms;
        public int Pid, Interval, Cpu = -1, SystemCpu = -1, Late, Heartbeats;
        public uint Lost;
        public long Rx = -1, Tx = -1, Errors = -1, NicDrops = -1, Down = -1, Up = -1;
        public string Phase = "", Role = "";
        public TrafficSlice Traffic;
        public bool Uncertain, SteamJoin;
        public bool Specific { get { return Traffic != null && Traffic.Available && !Uncertain; } }
        public bool InGame { get { return Pid > 0 && Phase == "InGame"; } }
        public int[] Pings = {-2,-2,-2};
        public Task<int>[] Jobs;
        public List<string> Notes = new List<string>();
        public DateTime Time { get { return Clock.Local(Ms); } }
        public void Complete()
        {
            if (Jobs == null) return;
            for (int i=0;i<Jobs.Length;i++) Pings[i] = Jobs[i].Status == TaskStatus.RanToCompletion ? Jobs[i].Result : -2;
            Jobs = null;
        }
    }

    internal sealed class Sources : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Route
        {
            public uint Destination, Mask, Policy, NextHop, Interface, Type, Protocol, Age, As, Metric, M2, M3, M4, M5;
        }
        [DllImport("iphlpapi.dll")] static extern uint GetBestRoute(uint addr, uint source, out Route route);
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        private readonly IPAddress[] targets = { null, IPAddress.Parse("1.1.1.1"), IPAddress.Parse("8.8.8.8") };
        private NetworkInterface adapter;
        private int index = -1;
        private IPInterfaceStatistics nic;
        private UdpStatistics four, six;
        private Process proc;
        private long previousMs, previousCpu, previousIdle, previousTotal, scan;
        public readonly GameLog Current = new GameLog("current"), Previous = new GameLog("previous");
        public string Network = "Netzwerk";
        public Sources()
        {
            RefreshRoute();
            Previous.Refresh(null);
            Current.Refresh(null);
        }
        private void RefreshRoute()
        {
            try
            {
                Route route;
                if (GetBestRoute(0x01010101, 0, out route) == 0)
                {
                    targets[0] = route.NextHop == 0 ? null : new IPAddress((long)route.NextHop);
                    if (index == (int)route.Interface && adapter != null) return;
                    foreach (var a in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (a.OperationalStatus != OperationalStatus.Up || !a.Supports(NetworkInterfaceComponent.IPv4)) continue;
                        if (a.GetIPProperties().GetIPv4Properties().Index != route.Interface) continue;
                        adapter = a;
                        index = (int)route.Interface;
                        nic = null;
                        Network = a.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "WLAN" :
                            a.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? "Ethernet" : "Netzwerk";
                        return;
                    }
                }
                else targets[0] = null;
            }
            catch (NetworkInformationException) { targets[0] = null; }
            adapter = null;
            nic = null;
            Network = "Kein Adapter";
        }
        // -1 steht ausschließlich für Timeout. Lokale Fehler und fehlendes Gateway sind -2.
        private static async Task<int> Probe(IPAddress target)
        {
            if (target == null) return -2;
            try
            {
                using (var ping = new Ping())
                {
                    var r = await ping.SendPingAsync(target, 850).ConfigureAwait(false);
                    if (r.Status == IPStatus.Success) return (int)r.RoundtripTime;
                    return r.Status == IPStatus.TimedOut ? -1 : -2;
                }
            }
            catch (Exception) { return -2; }
        }
        private static long Delta(long now, long then) { return now >= then ? now - then : -1; }
        public Sample Measure(long ms, bool ping)
        {
            var s = new Sample { Ms=ms };
            long now = Stopwatch.GetTimestamp();
            if (previousMs != 0) s.Interval=(int)((now-previousMs)*1000/Stopwatch.Frequency);
            previousMs = now;
            if (ms >= scan) { scan=ms+10000; RefreshRoute(); }
            if (ping) s.Jobs = Array.ConvertAll(targets, Probe);
            try
            {
                if (proc == null || proc.HasExited)
                {
                    if (proc != null) proc.Dispose();
                    proc = Clock.FindGame();
                    previousCpu = 0;
                }
                if (proc != null)
                {
                    s.Pid = proc.Id;
                    long cpu = proc.TotalProcessorTime.Ticks;
                    if (previousCpu > 0 && s.Interval>0)
                        s.Cpu = Math.Min(100,(int)Math.Round((cpu-previousCpu)/100.0/s.Interval/Environment.ProcessorCount));
                    previousCpu = cpu;
                }
            }
            catch (Exception) { if (proc != null) proc.Dispose(); proc=null; }
            long idle,kernel,user;
            if (GetSystemTimes(out idle,out kernel,out user))
            {
                long total=kernel+user;
                if (previousTotal>0 && total>previousTotal)
                    s.SystemCpu=(int)Math.Max(0,Math.Round(100.0*(1.0-(double)(idle-previousIdle)/(total-previousTotal))));
                previousTotal=total;
                previousIdle=idle;
            }
            try
            {
                var ip=IPGlobalProperties.GetIPGlobalProperties();
                var a=ip.GetUdpIPv4Statistics();
                var b=System.Net.Sockets.Socket.OSSupportsIPv6 ? ip.GetUdpIPv6Statistics() : null;
                if (four!=null)
                {
                    s.Rx=Delta(a.DatagramsReceived+(b?.DatagramsReceived??0),four.DatagramsReceived+(six?.DatagramsReceived??0));
                    s.Tx=Delta(a.DatagramsSent+(b?.DatagramsSent??0),four.DatagramsSent+(six?.DatagramsSent??0));
                    s.Errors=Delta(a.IncomingDatagramsWithErrors+(b?.IncomingDatagramsWithErrors??0),
                        four.IncomingDatagramsWithErrors+(six?.IncomingDatagramsWithErrors??0));
                }
                four=a; six=b;
            }
            catch (NetworkInformationException) { four=six=null; }
            try
            {
                if (adapter != null)
                {
                    var m=adapter.GetIPStatistics();
                    if (nic != null && s.Interval>0)
                    {
                        s.Up=Delta(m.BytesSent,nic.BytesSent)*1000/s.Interval;
                        s.Down=Delta(m.BytesReceived,nic.BytesReceived)*1000/s.Interval;
                        s.NicDrops=Delta(m.IncomingPacketsDiscarded+m.OutgoingPacketsDiscarded+m.IncomingPacketsWithErrors+m.OutgoingPacketsWithErrors,
                            nic.IncomingPacketsDiscarded+nic.OutgoingPacketsDiscarded+nic.IncomingPacketsWithErrors+nic.OutgoingPacketsWithErrors);
                    }
                    nic=m;
                }
            }
            catch (NetworkInformationException) { adapter=null; nic=null; }
            int old=Current.Stats.Game;
            var before = Current.Stats;
            Current.Refresh(note => { if (!s.Notes.Contains(note)) s.Notes.Add(note); });
            if (before != Current.Stats) Previous.Refresh(null);
            if (s.Pid > 0 && Current.Ready)
            {
                s.Phase=Current.Stats.Phase;
                s.Role=Current.Stats.Role;
                s.SteamJoin=Current.Steam && (s.InGame || s.Phase=="InGameSavingMap");
                if (before==Current.Stats) s.Heartbeats=Math.Max(0,Current.Stats.Game-old);
            }
            return s;
        }
        public void Dispose() { if (proc!=null) proc.Dispose(); }
    }
}
