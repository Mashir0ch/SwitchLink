using System;
using System.Net;
using System.Net.Sockets;
using System.Linq;
using System.IO;
using System.Runtime.Serialization;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;

partial class Link {
    static void Test(bool ok){if(!ok)throw new Exception("Test failed");}
    static void DiscoveryTests() {
        Test(Lan.Local(IPAddress.Parse("192.168.1.40"))&&!Lan.Local(IPAddress.Parse("8.8.8.8")));
        var mask=IPAddress.Parse("255.255.254.0");
        var wifi=new Lan.Path(IPAddress.Parse("192.168.0.6"),mask,"Wi-Fi");
        var other=new Lan.Path(IPAddress.Parse("172.22.1.7"),IPAddress.Parse("255.255.255.0"),"Virtual");
        Test(wifi.Broadcast.ToString()=="192.168.1.255" && other.Broadcast.ToString()=="172.22.1.255");
        Test(wifi.Contains(IPAddress.Parse("192.168.1.14"))&&!wifi.Contains(IPAddress.Parse("192.168.2.14")));
        string id=new string('A',64);
        Test(Lan.Match("SwitchLink/2/host/"+id,id));
        Test(!Lan.Match("SwitchLink/2/host/"+id,new string('B',64)));
        Test(!Lan.Match("SwitchLink/2/host/",""));
        // No real adapters or external traffic. Use a private test port pair.
        IPAddress first=IPAddress.Parse("127.0.0.1"),second=IPAddress.Parse("127.0.0.2");
        var h=new Lan.Path(first,IPAddress.Parse("255.0.0.0"),"Host");
        var p=new Lan.Path(second,IPAddress.Parse("255.0.0.0"),"PC");
        using(var host=new Lan(true,id,new List<Lan.Path>{h},49851,49852))
        using(var pc=new Lan(false,"",new List<Lan.Path>{p},49851,49852)) {
            Test(host.Accepts(second)&&!host.Accepts(first)&&!host.Accepts(IPAddress.Parse("192.168.0.6")));
            Test(host.Problem=="" && pc.Problem=="");
            using(var query=new UdpClient(new IPEndPoint(second,0))) {
                var data=System.Text.Encoding.ASCII.GetBytes("SwitchLink/2/find");
                query.Send(data,data.Length,new IPEndPoint(first,49851));
                for(int i=0;i<50 && query.Available==0;i++){host.Poll();Thread.Sleep(10);}
                Test(query.Available>0);
                var peer=new IPEndPoint(IPAddress.Any,0);
                byte[] response=query.Receive(ref peer);
                Test(Lan.Match(System.Text.Encoding.ASCII.GetString(response),id));
                using(var beacon=new UdpClient(new IPEndPoint(first,0))) {
                    beacon.Send(response,response.Length,new IPEndPoint(second,49852));
                    IPAddress result=null;
                    for(int i=0;i<50 && result==null;i++){result=pc.Poll();Thread.Sleep(10);}
                    Test(first.Equals(result));
                }
            }
        }
        Console.WriteLine("LAN routes, query, reply and announcement OK");
    }
    static void UpdateTests(string dir) {
        string manifest=File.ReadAllText(Path.Combine(dir,"update.txt"));
        string digest;
        Version v=Updater.Verify(manifest,out digest);
        Test(v.Equals(typeof(Link).Assembly.GetName().Version));
        byte[] binary=File.ReadAllBytes(Path.Combine(dir,"SwitchLink.exe"));
        Updater.VerifyFile(binary,digest);
        binary[0]^=1;
        try{Updater.VerifyFile(binary,digest);Test(false);}catch(CryptographicException){}
        try{Updater.Verify(manifest.Replace(v.ToString(),"2.9.9.9"),out digest);Test(false);}catch(CryptographicException){}
        string path=Path.GetTempFileName();
        try {
            File.WriteAllText(path,"original");
            try{Updater.Replace(binary,path,file=>{throw new IOException();});Test(false);}catch(IOException){}
            Test(File.ReadAllText(path)=="original");
            Updater.Replace(binary,path,file=>Test(File.ReadAllBytes(file).SequenceEqual(binary)));
            Test(File.ReadAllText(path+".previous")=="original");
        } finally {File.Delete(path);File.Delete(path+".previous");}
        Console.WriteLine("Release signature, file integrity and rollback OK");
    }
    static void TransferTests() {
        string dir=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            foreach(var bad in new[]{"../bad","..","/test","name:stream","CON.txt","a\\b","bad."}) {
                try{using(new IncomingFile(dir,bad,3))Test(false);}catch(InvalidDataException){}
            }
            using(var f=new IncomingFile(dir,"first.txt",9)){
                f.Append(new byte[]{1,2});
                try{f.Commit();Test(false);}catch(InvalidDataException){}
            }
            using(var f=new IncomingFile(dir,"first.txt",1)){
                try{f.Append(new byte[]{1,2});Test(false);}catch(InvalidDataException){}
            }
            Test(!Directory.EnumerateFiles(dir).Any());
            foreach(string name in new[]{"файл.txt","файл (1).txt"}) {
                using(var f=new IncomingFile(dir,"файл.txt",3)){
                    f.Append(new byte[]{7,8});f.Append(new byte[]{9});
                    Test(f.Commit()==name);
                }
                Test(File.ReadAllBytes(Path.Combine(dir,name)).SequenceEqual(new byte[]{7,8,9}));
            }
        }finally{Directory.Delete(dir,true);}
        var area=new System.Drawing.Rectangle(-1920,-80,1920,1040);
        Test(area.Contains(WindowBounds(area)));
        Test(Advance(0,0,100)==100 && Advance(100,109,100)==200 && Advance(200,720,100)==820);
        Console.WriteLine("File collisions, traversal, interrupted transfer, monitor bounds and pacing OK");
    }
    public static void Check(string dir) {
        TransferTests();
        DiscoveryTests();
        var x=(Link)FormatterServices.GetUninitializedObject(typeof(Link));
        GC.SuppressFinalize(x);var m=new MemoryStream();x.write=new BinaryWriter(m);
        x.Send(1,1280);x.Send(5,-40,79);x.Send(7,3,0,new byte[]{1,2,3});x.Send(0);
        m.Position=0;var r=new BinaryReader(m);
        foreach(var n in new[]{1,1280,0,5,-40,79,7,3,0})Test(r.ReadInt32()==n);
        Test(r.ReadBytes(3).Last()==3&&r.ReadInt32()==0);
        var secret=Guid.NewGuid().ToByteArray();Test(x.Unprotect(x.Protect(secret)).SequenceEqual(secret));
        Console.WriteLine("Protocol and protected data OK");
        UpdateTests(dir);
    }
}
class Run{static void Main(string[] args){Link.Check(args.Length==0?"dist":args[0]);}}
