using System;
using System.IO;
using System.Net;
using System.Text;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyVersion("2.0.0.0")]
namespace Fabrik
{
    internal static class Updates
    {
        public static readonly Version Current=typeof(Updates).Assembly.GetName().Version;
        private const string Root="https://github.com/Dreepa/factognose/releases/";
        private const string PublicKey="<RSAKeyValue><Modulus>tsE7VcAbuqshqjzdkLIEfVzdi1eqIeIbqzsUYQkBGXPhF17hrFnDHyHjnaV3/RrSs0ZlFxEv0zg8wi+Ao83JjCd7aCdp7bWqA8kFskVKkeEYr029YEqRl8RpYawrQyI2jaQkss4WAKwPmMxdoBsauUwICQrDOwsJFyXIpiD63T+9WZcEEFGwBCZl3bNTJhUkvta1qBN9uMpxGnpTXeYZ/5CeJHsz1kVffDbg+dGrw+ep7cfLYZRti7vX6u5SGdXFjPFq0DRASGZwwaZ1dDdE2KsiP/R4lGiduwllUMhqCO+M5a91oPtJ6HKFpDD5eW9WdH7mNB2lRItZubm2OCG53JFVMWj2Xt9g4iple23dD/6S7GoQZ+kGFWzVIIitzgz6sUwO2lAdulH6wGZfs9jxhp9vAYCJfFKp+9HZq9DFtvp3I/PUgNlrzRqZyRJ2mRg1xfH2bZK/3qzznR80/h7EmsoL0Gho5Elg60gc3q/v8PNr61yLBvN97U2WwapTInIl</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";
        private static byte[] Download(string suffix,int max)
        {
            ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
            var req=(HttpWebRequest)WebRequest.Create(Root+suffix);
            req.UserAgent="Factognose/"+Current;
            req.Timeout=6000; req.ReadWriteTimeout=6000;
            using(var res=req.GetResponse())
            using(var input=res.GetResponseStream())
            using(var output=new MemoryStream())
            {
                if(res.ResponseUri.Scheme!="https" || res.ContentLength>max) throw new InvalidDataException();
                var chunk=new byte[8192];
                int n;
                while((n=input.Read(chunk,0,chunk.Length))>0)
                {
                    if(output.Length+n>max) throw new InvalidDataException();
                    output.Write(chunk,0,n);
                }
                return output.ToArray();
            }
        }
        internal static Version Verify(string manifest,byte[] content)
        {
            string[] fields=manifest.Trim().Split(' ');
            Version v;
            if(fields.Length!=3 || !Version.TryParse(fields[0],out v) || v.ToString(4)!=fields[0])
                throw new InvalidDataException();
            using(var rsa=new RSACryptoServiceProvider())
            using(var sha=SHA256.Create())
            {
                rsa.PersistKeyInCsp=false;
                rsa.FromXmlString(PublicKey);
                if(!rsa.VerifyData(Encoding.ASCII.GetBytes("Factognose "+fields[0]+" "+fields[1]),"SHA256",
                    Convert.FromBase64String(fields[2]))) throw new CryptographicException();
                if(content!=null && Convert.ToBase64String(sha.ComputeHash(content))!=fields[1])
                    throw new CryptographicException();
            }
            return v;
        }
        internal static byte[] Fetch(Version installed)
        {
            var manifest=Encoding.ASCII.GetString(Download("latest/download/update.txt",2048));
            var v=Verify(manifest,null);
            if(v<=installed)return null;
            var bytes=Download("download/v"+v+"/FactorioMonitor.exe",4194304);
            Verify(manifest,bytes);
            return bytes;
        }
        internal static void Replace(string file,byte[] bytes)
        {
            string temp=file+"."+Guid.NewGuid().ToString("N")+".new";
            string old=file+"."+Current+".vorher";
            try {
                using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                { f.Write(bytes,0,bytes.Length); f.Flush(true); }
                File.Move(file,old);
                try { File.Move(temp,file); }
                catch { File.Move(old,file); throw; }
            } finally { if(File.Exists(temp))File.Delete(temp); }
        }
        public static bool Launch()
        {
            if(new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
                return true;
            var file=Application.ExecutablePath;
            string state="ok";
            try {
                var bytes=Fetch(Current);
                if(bytes!=null){ Replace(file,bytes); state="installed"; }
            } catch(Exception) { state="offline"; }
            try {
                Process.Start(new ProcessStartInfo(file,"--update-"+state){UseShellExecute=true,Verb="runas"});
            } catch(System.ComponentModel.Win32Exception ex) {
                if(ex.NativeErrorCode!=1223)MessageBox.Show("Windows konnte den Monitor nicht starten. "+ex.Message);
            }
            return false;
        }
    }
}
