using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace Fabrik
{
    // Kein Mitschnitt. Nur Anzahl, Richtung und Zeitpunkt der UDP-Ereignisse des Spiels.
    internal sealed class TrafficSlice
    {
        public int Received, Sent, GapIn, GapOut, SentInGap;
        public bool Available, ViaSteam;
        public string Label { get { return ViaSteam ? "Steam-UDP" : "Factorio-UDP"; } }
    }

    internal sealed class TrafficCounter
    {
        private readonly object gate = new object();
        private readonly List<long> times = new List<long>();
        private long lastIn, lastOut, consumed;
        private int sinceIn, pid, late;
        public int Late { get { lock (gate) return late; } }
        public void Watch(int process)
        {
            lock (gate)
            {
                if (process == pid) return;
                pid = process;
                times.Clear();
                lastIn = lastOut = consumed = sinceIn = 0;
            }
        }

        public void Add(int process, long utcMs, bool incoming)
        {
            lock (gate)
            {
                if (pid == 0 || process != pid) return;
                if (utcMs < consumed || times.Count >= 100000) { late++; return; }
                times.Add(utcMs * 2 + (incoming ? 0 : 1));
            }
        }

        // ETW liefert für verschiedene CPUs teilweise vertauschte Ereignisse in Blöcken.
        // Erst nach einer kurzen Wartezeit sortieren und anhand der Windows-Zeit zuordnen.
        public TrafficSlice Read(int process, long start, long end)
        {
            var s = new TrafficSlice();
            lock (gate)
            {
                if (process == 0 || process != pid) return s;
                times.Sort();
                int n = 0;
                foreach (long value in times)
                {
                    long ms = value / 2;
                    if (ms >= end) break;
                    n++;
                    if (ms < start) continue;
                    if ((value & 1) == 0)
                    {
                        if (lastIn > 0 && ms - lastIn > s.GapIn)
                        {
                            s.GapIn = (int)Math.Min(int.MaxValue, ms - lastIn);
                            s.SentInGap = sinceIn;
                        }
                        s.Received++;
                        lastIn = ms;
                        sinceIn = 0;
                    }
                    else
                    {
                        if (lastOut > 0) s.GapOut = (int)Math.Min(int.MaxValue, Math.Max(s.GapOut, ms - lastOut));
                        s.Sent++;
                        lastOut = ms;
                        sinceIn++;
                    }
                }
                times.RemoveRange(0, n);
                consumed = end;
                s.Available = lastIn > 0 && lastOut > 0 && end - Math.Max(lastIn, lastOut) < 5000;
                if (end - Math.Max(lastIn, lastOut) > 5000) lastIn = lastOut = sinceIn = 0;
            }
            return s;
        }
    }

    // Windows x64, evntrace.h und evntcons.h. Nur die benutzten ABI-Felder sind benannt.
    internal sealed class GameTraffic : IDisposable
    {
        [StructLayout(LayoutKind.Explicit, Size=448)]
        private struct LogFile
        {
            [FieldOffset(8)] public IntPtr LoggerName;
            [FieldOffset(28)] public uint ProcessTraceMode;
            [FieldOffset(424)] public IntPtr EventRecordCallback;
        }
        [StructLayout(LayoutKind.Explicit, Size=112)]
        private struct Record
        {
            [FieldOffset(16)] public long Time;
            [FieldOffset(24)] public Guid Provider;
            [FieldOffset(40)] public ushort Id;
            [FieldOffset(42)] public byte Version;
            [FieldOffset(86)] public ushort UserDataLength;
            [FieldOffset(96)] public IntPtr UserData;
        }
        [StructLayout(LayoutKind.Explicit, Size=632)]
        private struct Properties
        {
            [FieldOffset(0)] public uint Size;
            [FieldOffset(24)] public Guid Guid;
            [FieldOffset(40)] public uint Clock;
            [FieldOffset(44)] public uint Flags;
            [FieldOffset(48)] public uint BufferKB;
            [FieldOffset(64)] public uint Mode;
            [FieldOffset(68)] public uint Flush;
            [FieldOffset(88)] public uint Lost;
            [FieldOffset(100)] public uint BuffersLost;
            [FieldOffset(116)] public uint NameOffset;
        }
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void Callback(ref Record rec);
        private const string Dll = "advapi32.dll";
        [DllImport(Dll, CharSet=CharSet.Unicode)] static extern uint StartTraceW(out ulong handle, string name, ref Properties props);
        [DllImport(Dll)] static extern uint EnableTraceEx2(ulong handle, ref Guid provider, uint control, byte level, ulong any, ulong all, uint timeout, IntPtr param);
        [DllImport(Dll, CharSet=CharSet.Unicode)] static extern uint ControlTraceW(ulong handle, string name, ref Properties props, uint code);
        [DllImport(Dll, SetLastError=true)] static extern ulong OpenTraceW(ref LogFile file);
        [DllImport(Dll)] static extern uint ProcessTrace(ref ulong consumer, uint count, IntPtr start, IntPtr end);
        [DllImport(Dll)] static extern uint CloseTrace(ulong consumer);

        private static readonly Guid Network = new Guid("7dd42a49-5329-4832-8dfd-43d979153a88");
        private const ulong Invalid = ulong.MaxValue;
        private readonly string name = "FactorioMonitor-" + Guid.NewGuid().ToString("N");
        private readonly Callback callback;
        private readonly object gate = new object();
        private ulong session;
        private ulong consumer = Invalid;
        private Thread thread;
        private IntPtr nameBuffer;
        private volatile int filterPid, steamPid;
        public readonly TrafficCounter Counter = new TrafficCounter();
        public readonly TrafficCounter SteamCounter = new TrafficCounter();
        public volatile string State = "Aus";
        public volatile bool Active;
        public uint Lost { get; private set; }

        public GameTraffic() { callback = OnEvent; }
        public void Attach(string ownName)
        {
            if (!ownName.StartsWith("FactorioMonitor-",StringComparison.Ordinal) || consumer!=Invalid) return;
            nameBuffer = Marshal.StringToHGlobalUni(ownName);
            var log = new LogFile { LoggerName=nameBuffer, ProcessTraceMode=0x10000100,
                EventRecordCallback=Marshal.GetFunctionPointerForDelegate(callback) };
            consumer = OpenTraceW(ref log);
            if (consumer == Invalid)
            {
                State = "ETW-Leser " + Marshal.GetLastWin32Error();
                Dispose();
                return;
            }
            Active = true;
            State = "ETW aktiv";
            thread = new Thread(Consume) { IsBackground = true, Name = "Spielverkehr" };
            thread.Start();
        }
        public void Watch(int pid) { Counter.Watch(pid); filterPid = pid; }
        public void WatchSteam(int pid) { SteamCounter.Watch(pid); steamPid = pid; }
        private void OnEvent(ref Record rec)
        {
            int id = rec.Id;
            if (filterPid == 0 || (id != 42 && id != 43 && id != 58 && id != 59) ||
                rec.Version != 0 || rec.Provider != Network || rec.UserDataLength < 4 ||
                rec.UserData == IntPtr.Zero) return;
            int pid=Marshal.ReadInt32(rec.UserData);
            if (pid == 0 || (pid!=filterPid && pid!=steamPid)) return;
            // ProcessTrace konvertiert QPC ohne RAW_TIMESTAMP automatisch in FILETIME.
            var counter=pid==filterPid ? Counter : SteamCounter;
            counter.Add(pid, rec.Time / 10000 + 50491123200000L, id == 43 || id == 59);
        }
        private static Properties Options()
        {
            return new Properties { Size = 632, Guid = Guid.NewGuid(), Clock = 1, Flags = 0x20000,
                BufferKB = 32, Mode = 0x10000100, Flush = 1, NameOffset = 120 };
        }
        public void Start()
        {
            lock (gate)
            {
                if (session != 0) return;
                try
                {
                    var p = Options();
                    ulong handle;
                    uint code = StartTraceW(out handle, name, ref p);
                    if (code != 0) { State = "ETW-Start " + code; return; }
                    session = handle;
                    var guid = Network;
                    code = EnableTraceEx2(session, ref guid, 1, 4, 0, 0, 1500, IntPtr.Zero);
                    if (code != 0) { State = "ETW-Quelle " + code; Dispose(); return; }
                    Attach(name);
                }
                catch (Exception ex) { State = ex.GetType().Name; Dispose(); }
            }
        }
        private void Consume()
        {
            ulong h = consumer;
            uint err = ProcessTrace(ref h, 1, IntPtr.Zero, IntPtr.Zero);
            Active = false;
            if (err != 0) State = "ETW-Ende " + err;
            GC.KeepAlive(callback);
        }
        public void UpdateLoss()
        {
            lock (gate)
            {
                if (session == 0) return;
                var p = Options();
                if (ControlTraceW(session, null, ref p, 0) == 0) Lost = p.Lost + p.BuffersLost;
            }
        }
        public void Dispose()
        {
            lock (gate)
            {
                if (session != 0)
                {
                    var p = Options();
                    uint code = ControlTraceW(session, null, ref p, 1);
                    if (code == 0 || code == 4201) session = 0;
                    else State = "ETW-Stopp " + code;
                }
                if (consumer != Invalid) { CloseTrace(consumer); consumer = Invalid; }
                if (thread != null && thread.IsAlive) thread.Join(1800);
                if (nameBuffer != IntPtr.Zero) { Marshal.FreeHGlobal(nameBuffer); nameBuffer = IntPtr.Zero; }
                Active=false;
            }
        }
    }
}
