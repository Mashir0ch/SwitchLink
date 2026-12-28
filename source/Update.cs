using System;
using System.IO;
using System.Net;
using System.Text;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

static class Updater {
    const string Root="https://raw.githubusercontent.com/Mashir0ch/SwitchLink/main/dist/";
    const string Modulus="4YlLjzBb1EHqDQgGRY4BKqoEyJfnjFj29fN3Cc5qxKyDSuPEvx1k/BWbGP4OUp9eN+9N8BoTls7qxZQuXp0Yzz6pFq4Fp+zJkUzh99wqTgFHwwe1pREe0NCCwXlLQAOLdTdMalO6IM8QMjKaoPQ3WEBkUNzxNAbs8x++p+rZ6GYdUyQoNxhtDhYRK4EFQB4gP7yW39TMVC+2ukidwiuz6FFlhyYvkH+C0mBcpFX58gsiTm27VfMe7Yt//iIdDuv32sFxwqq/cuBTvhfsY1bFIvGw3/OWRMhIyMam8b/ds1snoR/qUdR8ZImYN1VEeflopc+PTGwYLqxVi/Z2dgtxilWTD0FaGeRRPeacjijkHOad4AMLGXI8nHyfxGWdVFFGXPRT2brt7D9Oywdt3EPcilejf4U7OMRUZV5lbR8Quzo3GMjRzRL1hyeATK32/5Ijh0Aq9Q4XHHl9zvgAwZmXMaNO2E2qMty5JOjovR9YSBnMw+vTZ9MkwEfQF6xQJVr7";
    static readonly Version Current=Assembly.GetExecutingAssembly().GetName().Version;
    public static string VersionText {get{return Current.ToString(3);}}

    internal static Version Verify(string manifest,out string digest) {
        string[] lines=manifest.Replace("\r","").TrimEnd('\n').Split('\n');
        Version version;
        if(lines.Length!=3 || !Version.TryParse(lines[0],out version) || lines[1].Length!=64)
            throw new InvalidDataException();
        digest=lines[1];
        byte[] msg=Encoding.ASCII.GetBytes(lines[0]+"\n"+digest+"\n");
        using(var rsa=RSA.Create()) {
            rsa.ImportParameters(new RSAParameters{Modulus=Convert.FromBase64String(Modulus),Exponent=new byte[]{1,0,1}});
            if(!rsa.VerifyData(msg,Convert.FromBase64String(lines[2]),HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))
                throw new CryptographicException();
        }
        return version;
    }
    internal static void VerifyFile(byte[] bytes,string digest) {
        using(var sha=SHA256.Create()) {
            string hash=BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","");
            if(!hash.Equals(digest,StringComparison.OrdinalIgnoreCase)) throw new CryptographicException();
        }
    }
    static byte[] Download(string file,int limit,int timeout) {
        var request=(HttpWebRequest)WebRequest.Create(Root+file);
        request.UserAgent="SwitchLink/"+VersionText;
        request.AllowAutoRedirect=false;
        request.Timeout=request.ReadWriteTimeout=timeout;
        request.CachePolicy=new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
        using(var response=(HttpWebResponse)request.GetResponse()) {
            if(response.StatusCode!=HttpStatusCode.OK || response.ContentLength>limit)throw new InvalidDataException();
            using(var src=response.GetResponseStream())
            using(var buffer=new MemoryStream()) {
                var chunk=new byte[16384];
                int n;
                while((n=src.Read(chunk,0,chunk.Length))>0) {
                    if(buffer.Length+n>limit)throw new InvalidDataException();
                    buffer.Write(chunk,0,n);
                }
                return buffer.ToArray();
            }
        }
    }
    internal static byte[] Check(Action downloading) {
        ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
        var manifest=Encoding.ASCII.GetString(Download("update.txt",2048,3500));
        string digest;
        Version next=Verify(manifest,out digest);
        if(next.CompareTo(Current)<=0) return null;
        downloading();
        byte[] binary=Download("SwitchLink.exe?v="+next,16*1024*1024,12000);
        VerifyFile(binary,digest);
        return binary;
    }
    // Windows permits a running image to be renamed in its own directory.
    // Keep the previous binary until the new instance has launched.
    internal static void Replace(byte[] binary,string path,Action<string> launch) {
        string incoming=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        string backup=path+".previous";
        try {
            using(var f=new FileStream(incoming,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                f.Write(binary,0,binary.Length);f.Flush(true);
            }
            if(File.Exists(backup))throw new IOException("Previous version still in use");
            File.Move(path,backup);
            try {
                File.Move(incoming,path);
                launch(path);
            } catch {
                if(File.Exists(path))File.Move(path,incoming);
                File.Move(backup,path);throw;
            }
        } finally {if(File.Exists(incoming))File.Delete(incoming);}
    }
    public static void Install(byte[] binary) {
        Replace(binary,Application.ExecutablePath,path=>{
            if(Process.Start(new ProcessStartInfo(path,"--updated"){UseShellExecute=false})==null)
                throw new IOException();
        });
    }
}
partial class Link {
    void CheckUpdate(bool startup) {
        if(checking || busy)return;
        checking=true;
        updateText="Проверяю обновления…";
        check.Enabled=false;
        updateHelp.Text=updateText;
        Invalidate();
        Task.Run(()=>{
            byte[] binary=null;
            string message="Установлена последняя версия";
            try {
                binary=Updater.Check(()=>{
                    BeginInvoke(new Action(()=>{
                        updateText="Скачиваю новую версию…";
                        updateHelp.Text=updateText;Invalidate();
                    }));
                });
            } catch(CryptographicException) {message="Подпись не прошла проверку. Обновление отменено.";}
              catch(Exception) {message="GitHub недоступен. Можно работать без обновления.";}
            if(closing || !IsHandleCreated)return;
            BeginInvoke(new Action(()=>{
                if(closing)return;
                checking=false;check.Enabled=true;
                if(binary!=null) {
                    if(busy)message="Новая версия установится при следующем запуске.";
                    else {
                        try {Updater.Install(binary);Close();return;}
                        catch {message="Не удалось обновить файл. Проверь права на папку.";}
                    }
                }
                updateText=message;updateHelp.Text=message;Invalidate();
                if(queued.HasValue){bool role=queued.Value;queued=null;Start(role);}
                else if(startup && paired && !busy && !options && !initialAction) Start(pairedHost);
            }));
        });
    }
}
