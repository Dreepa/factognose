using System;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using System.Collections.Generic;

namespace Fabrik
{
    // One random capability per session. The relay only sees a derived routing ID.
    internal sealed class Invitation
    {
        public readonly string Code, Room;
        private readonly byte[] encryption, authentication;
        private static byte[] Derive(byte[] secret,string label)
        {
            using(var h=new HMACSHA256(secret)) return h.ComputeHash(Encoding.ASCII.GetBytes("Factognose/v1/"+label));
        }
        public Invitation(string code=null)
        {
            var key=new byte[18];
            if(code==null) { using(var rng=RandomNumberGenerator.Create())rng.GetBytes(key); }
            else {
                code=code.Trim();
                if(code.Length!=24)throw new FormatException();
                key=Convert.FromBase64String(code.Replace('-','+').Replace('_','/'));
                if(key.Length!=18)throw new FormatException();
            }
            Code=Convert.ToBase64String(key).Replace('+','-').Replace('/','_');
            Room=BitConverter.ToString(Derive(key,"room")).Replace("-","").ToLowerInvariant();
            encryption=Derive(key,"encryption");
            authentication=Derive(key,"authentication");
        }
        public byte[] Seal(byte[] input)
        {
            using(var aes=Aes.Create())
            using(var h=new HMACSHA256(authentication))
            {
                aes.Key=encryption; aes.GenerateIV();
                using(var cipher=aes.CreateEncryptor())
                {
                    var body=aes.IV.Concat(cipher.TransformFinalBlock(input,0,input.Length)).ToArray();
                    return body.Concat(h.ComputeHash(body)).ToArray();
                }
            }
        }
        public byte[] Open(byte[] data,int length)
        {
            if(length<64 || length>4096 || length%16!=0 || length>data.Length)throw new InvalidDataException();
            using(var h=new HMACSHA256(authentication))
            using(var aes=Aes.Create())
            {
                var tag=h.ComputeHash(data,0,length-32);
                int diff=0;
                for(int i=0;i<32;i++)diff|=tag[i]^data[length-32+i];
                if(diff!=0)throw new CryptographicException();
                aes.Key=encryption; aes.IV=data.Take(16).ToArray();
                using(var cipher=aes.CreateDecryptor())return cipher.TransformFinalBlock(data,16,length-48);
            }
        }
    }

    // Only numeric measurements are serialized. No arbitrary text crosses the link.
    internal sealed class Reading
    {
        internal long Time;
        internal int[] Values;
        public const int Width=18;
        public const string Columns="rolle;quelle;rx;tx;rx_pause_ms;tx_pause_ms;router_ms;cloudflare_ms;google_ms;cpu_spiel;cpu_pc;udp_fehler;adapter_fehler;heartbeat;unsicher;intervall_ms;markiert;im_spiel";
        internal static Reading From(Sample s,History history)
        {
            var t=s.Specific?s.Traffic:null;
            int marks=history.Notes.Count(n=>n.Mark && n.Ms>=s.Ms && n.Ms<s.Ms+500);
            return new Reading { Time=s.Ms,Values=new[]{
                s.Role=="Server"?2:s.Role=="Client"?1:0,t==null?0:t.ViaSteam?2:1,
                t?.Received??-1,t?.Sent??-1,t?.GapIn??-1,t?.GapOut??-1,s.Pings[0],s.Pings[1],s.Pings[2],
                s.Cpu,s.SystemCpu,(int)s.Errors,(int)s.NicDrops,s.Heartbeats,s.Uncertain?1:0,s.Interval,marks,s.InGame?1:0}};
        }
        internal static string Stamp(long ms) {return new DateTime(ms*10000,DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ss.fffZ",CultureInfo.InvariantCulture);}
    }

    internal sealed class Pairing : IDisposable
    {
        const string Endpoint="wss://factognose-relay.raum11.workers.dev/v1";
        public readonly Invitation Invite;
        public readonly bool Master;
        private readonly Recorder r;
        private readonly CancellationTokenSource stop=new CancellationTokenSource();
        private readonly long begin=Clock.Ms;
        private long received, bestDelay=long.MaxValue, offset, syncTime;
        private int rows;
        public volatile string State="Verbinde …";
        public volatile string Comparison="";
        private readonly List<WindowRow> recent=new List<WindowRow>();
        private string lastEvent="";
        private sealed class WindowRow
        {
            public long Time;
            public int[] Local,Partner;
            public bool Reliable;
        }
        public Task Work {get; private set;}
        public Pairing(Recorder recorder,bool master,Invitation invite)
        {r=recorder;Master=master;Invite=invite;}
        public void Start(){ Work=Task.Run(Run); }
        public void Dispose(){stop.Cancel();}
        private async Task Run()
        {
            string file=Path.Combine(r.Folder,"Vergleich-"+DateTime.Now.ToString("HHmmssfff")+".csv");
            int retry=1;
            while(!stop.IsCancellationRequested)
            {
                try {
                    using(var socket=new ClientWebSocket())
                    using(var reg=stop.Token.Register(socket.Abort))
                    {
                        socket.Options.SetRequestHeader("X-Factognose",Invite.Room);
                        socket.Options.SetRequestHeader("X-Role",Master?"master":"guest");
                        using(var setup=CancellationTokenSource.CreateLinkedTokenSource(stop.Token)){
                            setup.CancelAfter(12000);
                            await socket.ConnectAsync(new Uri(Endpoint),setup.Token);
                        }
                        State="Warte auf Gegenstelle …";
                        long priorRequest=0;
                        Task<byte[]> pending=null;
                        int misses=0;
                        while(!stop.IsCancellationRequested){
                            if(Master){
                                long sent=Clock.Ms;
                                byte[] query;
                                using(var stream=new MemoryStream())
                                using(var w=new BinaryWriter(stream)){
                                    w.Write((byte)1); w.Write(sent); w.Write(received); query=stream.ToArray();
                                }
                                await Send(socket,query);
                                if(pending==null)pending=Receive(socket);
                                if(await Task.WhenAny(pending,Task.Delay(2000,stop.Token))!=pending){
                                    if(++misses>=3)State="Warte auf Gegenstelle …";
                                    if(misses>=15)throw new TimeoutException();
                                    continue;
                                }
                                var answer=await pending;
                                pending=null;
                                Accept(answer,sent,Clock.Ms,file);
                                misses=0;
                                await Task.Delay(1800,stop.Token);
                            }else{
                                var read=Receive(socket);
                                if(await Task.WhenAny(read,Task.Delay(9000,stop.Token))!=read)throw new TimeoutException();
                                byte[] q=await read;
                                if(q.Length!=17 || q[0]!=1)throw new InvalidDataException();
                                long request=BitConverter.ToInt64(q,1);
                                if(request<=priorRequest || Math.Abs((double)Clock.Ms-request)>300000)throw new InvalidDataException();
                                priorRequest=request;
                                await Send(socket,Answer(request,BitConverter.ToInt64(q,9)));
                                State="Verbunden · Freigabe aktiv";
                            }
                            retry=1;
                        }
                    }
                }catch(Exception e){
                    if(stop.IsCancellationRequested)break;
                    State=e is CryptographicException?"Schlüssel prüfen":e is UnauthorizedAccessException?"Speichern fehlgeschlagen":"Verbindung wird erneuert …";
                    try{await Task.Delay(retry*1000,stop.Token);}catch(OperationCanceledException){break;}
                    retry=Math.Min(15,retry*2);
                }
            }
            State="Getrennt";
        }
        private async Task Send(ClientWebSocket socket,byte[] data)
        {
            var task=socket.SendAsync(new ArraySegment<byte>(Invite.Seal(data)),WebSocketMessageType.Binary,true,stop.Token);
            if(await Task.WhenAny(task,Task.Delay(8000,stop.Token))!=task)throw new TimeoutException();
            await task;
        }
        private async Task<byte[]> Receive(ClientWebSocket socket)
        {
            byte[] buf=new byte[4096];int n=0;
            while(n<buf.Length){
                var msg=await socket.ReceiveAsync(new ArraySegment<byte>(buf,n,buf.Length-n),stop.Token);
                if(msg.MessageType!=WebSocketMessageType.Binary)throw new IOException();
                n+=msg.Count;
                if(msg.EndOfMessage)return Invite.Open(buf,n);
            }
            throw new InvalidDataException();
        }
        internal byte[] Answer(long sent,long since)
        {
            long now=Clock.Ms;
            Reading[] selected;
            lock(r.Data)selected=r.Data.Rows.Where(s=>s.Ms>=begin && s.Ms>since && s.Ms<=now-5500)
                .Take(40).Select(s=>Reading.From(s,r.Data)).ToArray();
            using(var stream=new MemoryStream())
            using(var w=new BinaryWriter(stream)){
                w.Write((byte)2);w.Write(sent);w.Write(now);w.Write(selected.Length);
                foreach(var m in selected){w.Write(m.Time);foreach(int v in m.Values)w.Write(v);}
                return stream.ToArray();
            }
        }
        internal void Accept(byte[] answer,long sent,long now,string path)
        {
            using(var reader=new BinaryReader(new MemoryStream(answer))){
                if(reader.ReadByte()!=2 || reader.ReadInt64()!=sent || now<sent || now-sent>3000)throw new InvalidDataException();
                long remote=reader.ReadInt64();
                if(Math.Abs((double)remote-now)>300000)throw new InvalidDataException();
                long delay=now-sent;
                if(delay<bestDelay || now-syncTime>60000){bestDelay=delay;offset=remote-(sent+delay/2);syncTime=now;}
                int n=reader.ReadInt32();
                if(n<0 || n>40 || answer.Length!=21+n*(8+Reading.Width*4))throw new InvalidDataException();
                Directory.CreateDirectory(r.Folder);
                bool header=!File.Exists(path);
                using(var f=new StreamWriter(path,true,new UTF8Encoding(true))){
                    if(header)f.WriteLine("partner_utc;master_utc;uhrversatz_ms;abgleich_rtt_ms;"+
                        string.Join(";",Reading.Columns.Split(';').Select(c=>"partner_"+c))+";"+
                        string.Join(";",Reading.Columns.Split(';').Select(c=>"lokal_"+c)));
                    for(int i=0;i<n;i++){
                        long time=reader.ReadInt64();
                        if(time<=received || time%500!=0 || time>remote || time<remote-200000)throw new InvalidDataException();
                        int[] other=new int[Reading.Width];
                        for(int k=0;k<other.Length;k++)other[k]=reader.ReadInt32();
                        long aligned=Clock.Round(time-offset+250);
                        Reading local=null;
                        lock(r.Data){
                            var s=r.Data.Rows.LastOrDefault(x=>x.Ms==aligned);
                            if(s!=null)local=Reading.From(s,r.Data);
                        }
                        f.WriteLine(Reading.Stamp(time)+";"+(local==null?"":Reading.Stamp(aligned))+";"+offset+";"+bestDelay+";"+
                            string.Join(";",other)+";"+(local==null?new string(';',Reading.Width-1):string.Join(";",local.Values)));
                        f.Flush();
                        received=time;rows++;
                        Analyze(Path.ChangeExtension(path,"txt"),aligned,local,other);
                        Comparison=Describe(local,other)+lastEvent;
                    }
                }
                State="Verbunden · "+rows+" Intervalle";
            }
        }
        private void Analyze(string path,long ms,Reading local,int[] other)
        {
            var a=local?.Values;
            bool good=a!=null && a[17]==1 && other[17]==1 && a[0]+other[0]==3 &&
                a[1]==other[1] && a[1]>0 && a[14]==0 && other[14]==0 &&
                bestDelay<500 && a[15]<=800 && other[15]<=800;
            recent.Add(new WindowRow{Time=ms,Local=a,Partner=other,Reliable=good});
            if(recent.Count>13)recent.RemoveAt(0);
            if(recent.Count<5)return;
            var marked=recent[recent.Count-5];
            bool here=marked.Local!=null && marked.Local[16]>0;
            bool there=marked.Partner[16]>0;
            if(!here && !there)return;
            var valid=recent.Where(v=>v.Reliable && v.Time>=marked.Time-4000 && v.Time<=marked.Time+2000).ToArray();
            string source=here?(there?"beide":"lokal"):"Partner";
            string summary="Keine vergleichbaren Spielwerte";
            if(valid.Length>0){
                int hostTx=valid.Max(v=>(v.Local[0]==2?v.Local:v.Partner)[5]);
                int clientRx=valid.Max(v=>(v.Local[0]==1?v.Local:v.Partner)[4]);
                int clientTx=valid.Max(v=>(v.Local[0]==1?v.Local:v.Partner)[5]);
                int hostRx=valid.Max(v=>(v.Local[0]==2?v.Local:v.Partner)[4]);
                summary="Host sendet "+hostTx+" ms, Client empfängt "+clientRx+
                    " ms   |   Client sendet "+clientTx+" ms, Host empfängt "+hostRx+" ms";
            }
            lastEvent="   ·   Letzte Markierung im Vergleichsbericht";
            if(!File.Exists(path))File.AppendAllText(path,
                "FACTOGNOSE   /   Gemeinsame Markierungen (UTC der Masteruhr, Raster 500 ms)\r\n"+
                "Größte Abstände je Richtung von 4 s davor bis 2 s danach. Die Maxima müssen nicht gleichzeitig auftreten.\r\n"+
                "Nur vergleichbare Spielrollen mit gleicher UDP-Quelle und Abgleich-RTT unter 500 ms. Ein Abstand belegt keinen Paketverlust.\r\n\r\n",Encoding.UTF8);
            File.AppendAllText(path,Reading.Stamp(marked.Time)+"   "+source+"   "+valid.Length+"/13 Intervalle   "+summary+"\r\n",Encoding.UTF8);
        }
        private static string Describe(Reading local,int[] other)
        {
            if(local==null)return "Kein zeitgleicher lokaler Messwert";
            var a=local.Values;
            if(a[17]!=1 || other[17]!=1)return "Warte auf gemeinsame Partie";
            if(a[0]+other[0]!=3)return "Spielrollen prüfen";
            var host=a[0]==2?a:other; var client=a[0]==1?a:other;
            if(host[1]==0 || client[1]==0)return "Warte auf Spiel-UDP";
            if(host[1]!=client[1])return "Unterschiedliche UDP-Quellen";
            return "Host sendet  "+host[5]+" ms    ·    Client empfängt  "+client[4]+" ms";
        }
    }
}
