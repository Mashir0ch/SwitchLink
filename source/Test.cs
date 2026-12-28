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
    static void ShortcutTests(){
        var handler=new Shortcuts();
        const int F8=119;
        Test(!handler.Route(68,true,F8) && !handler.Route(9,true,F8));
        foreach(var pair in new[]{new[]{164,9},new[]{165,9},new[]{91,68},new[]{92,69},new[]{164,115}}) {
            Test(handler.Route(pair[0],true,F8));
            Test(!handler.Route(F8,true,F8));
            Test(handler.Route(pair[1],true,F8));
            Test(handler.Route(pair[1],true,F8));
            Test(handler.Route(pair[0],false,F8));
            Test(handler.Route(pair[1],false,F8));
            Test(!handler.Route(pair[1],true,F8));
        }
        handler.Route(91,true,F8);handler.Reset();
        Test(!handler.Route(68,true,F8));
        var q=new InputQueue();var data=new byte[1536];
        for(int i=0;i<1000;i++)Test(q.Push(5,-3,2));
        Test(q.Push(3,164,1)&&q.Push(3,9,1)&&q.Push(3,9,0)&&q.Push(3,164,0));
        Test(q.Push(4,1,1)&&q.Push(4,2,2)&&q.Push(0,0,0));
        Test(q.Drain(data)==84);
        var r=new BinaryReader(new MemoryStream(data));
        foreach(int n in new[]{5,-3000,2000,3,164,1,3,9,1,3,9,0,3,164,0,4,2,2,0,0,0})Test(n==r.ReadInt32());
        for(int i=0;i<40;i++) {
            for(int j=0;j<93;j++)Test(q.Push(3,j,i));
            Test(q.Drain(data)==93*12);
            for(int j=0;j<93;j++)Test(BitConverter.ToInt32(data,j*12+4)==j && BitConverter.ToInt32(data,j*12+8)==i);
        }
        Test(q.Drain(data)==0);
        Console.WriteLine("System chords, reset, mouse coalescing, input ordering and wrap OK");
    }
    static void VideoTests(){
        Test(ValidSize(1280,720)&&ValidSize(1920,1080)&&!ValidSize(1281,720)&&!ValidSize(1920,-2));
        var bytes=VideoHeader(3000,1280,720,7,-90,777);
        Test(bytes.Length==28);
        int i=0;
        foreach(int n in new[]{int.MinValue+1,3000,1280,720,7,-90,777}){
            Test(BitConverter.ToInt32(bytes,i)==n);i+=4;
        }
        Test(ParseTag(0)=="" && ParseTag(12345)=="");
        Test(ParseTag(VersionTag(new Version(1,2,33)))=="1.2.33");
        Test(ParseTag(CurrentTag)==Updater.VersionText);
        for(int mode=0;mode<Modes.Length;mode++){
            var packet=StatusPacket(Modes[mode]);
            Test(packet.Length==5 && packet[4]==mode && BitConverter.ToInt32(packet,0)==CurrentTag);
        }
        Test(StatusPacket("unknown")[4]==0 && TurboRequest!=H264Request);
        var stats=new PaintStats();
        stats.Reset(100);
        for(int j=1;j<=50;j++)stats.Painted(100+20*j);
        Test(stats.Sample(1099,1000)==null);
        Test(stats.Sample(1100,1000)=="50 FPS   ·   Макс. пауза 20 мс");
        Test(stats.Sample(2100,1000)=="0 FPS   ·   Макс. пауза 1000 мс");
        stats.Reset(2100);
        Test(stats.Sample(3100,1000)=="0 FPS");
        if(!Windows)Test(!GpuVideo.Available && FastJpeg.Open()==null);
        Console.WriteLine("Version exchange, legacy clients, mode reports and paint times OK");
        Console.WriteLine("Video negotiation header, dimensions and fallback OK");
    }
    public static void Check(string dir) {
        TransferTests();
        DiscoveryTests();
        var x=(Link)FormatterServices.GetUninitializedObject(typeof(Link));
        GC.SuppressFinalize(x);
        ShortcutTests();
        VideoTests();
        var secret=Guid.NewGuid().ToByteArray();Test(x.Unprotect(x.Protect(secret)).SequenceEqual(secret));
        Console.WriteLine("Protocol and protected data OK");
        UpdateTests(dir);
    }
}
class Run{static void Main(string[] args){Link.Check(args.Length==0?"dist":args[0]);}}
