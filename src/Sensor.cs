using System;
using System.Diagnostics;

namespace Fabrik
{
    internal static class Clock
    {
        public static long Ms { get { return DateTime.UtcNow.Ticks / 10000; } }
        public static long Round(long ms) { return ms - ms % 500; }
        public static DateTime Local(long ms) { return new DateTime(ms * 10000, DateTimeKind.Utc).ToLocalTime(); }
        public static Process FindGame(string name = "Factorio")
        {
            var ps = Process.GetProcessesByName(name);
            Process pick = null;
            foreach (var p in ps)
            {
                if (pick == null) pick = p;
                else p.Dispose();
            }
            return pick;
        }
    }

    // Beide Prozesse haben eigene Zähler. Die Steam-Zuordnung gilt ausschließlich
    // für einen im Factorio-Log erkannten Steam-Beitritt auf Client oder Host.
    internal sealed class SensorLink : IDisposable
    {
        internal readonly GameTraffic Trace = new GameTraffic();
        private Process steam;
        private int gameId;
        private long nextLookup;
        public volatile string State = "Starte Spiel-UDP";
        public bool Started { get { return Trace.Active; } }
        public void Start()
        {
            if (Started) return;
            Trace.Start();
            State=Trace.State;
        }
        public void Observe(Sample s)
        {
            if (!Started) { State=Trace.State; return; }
            if (gameId!=s.Pid)
            {
                gameId=s.Pid;
                Trace.Watch(gameId);
                Trace.WatchSteam(0);
                nextLookup=0;
            }
            if (!s.SteamJoin || gameId==0)
            {
                steam?.Dispose();
                steam=null;
                Trace.WatchSteam(0);
                nextLookup=0;
                return;
            }
            if ((steam==null && s.Ms>=nextLookup) || (steam!=null && steam.HasExited))
            {
                nextLookup=s.Ms+5000;
                steam?.Dispose();
                steam=Clock.FindGame("steam");
                Trace.WatchSteam(steam?.Id??0);
            }
        }
        internal static TrafficSlice Choose(bool steamJoin,TrafficSlice direct,TrafficSlice steam)
        {
            return steamJoin && steam.Available ? steam : direct;
        }
        public TrafficSlice Take(long ms, int pid, bool steamJoin, out int late, out uint lost)
        {
            late=0;
            lost=0;
            if (!Started || pid==0 || pid!=gameId) return null;
            var direct=Trace.Counter.Read(pid,ms,ms+500);
            var other=Trace.SteamCounter.Read(steam?.Id??0,ms,ms+500);
            other.ViaSteam=true;
            Trace.UpdateLoss();
            lost=Trace.Lost;
            late=Trace.Counter.Late+Trace.SteamCounter.Late;
            var result=Choose(steamJoin,direct,other);
            State=result.Available ? result.Label+" aktiv" : "Warte auf Spiel-UDP";
            return result;
        }
        public void Dispose()
        {
            Trace.Dispose();
            steam?.Dispose();
        }
    }
}
