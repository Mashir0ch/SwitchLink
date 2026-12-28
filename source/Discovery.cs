using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

// Each adapter gets a local sender. A second socket receives announcements even
// when a router or Wi-Fi driver drops one direction of broadcast traffic.
sealed class Lan : IDisposable {
    public const int Port = 48731;
    const int PcPort = 48732;
    const string Query = "SwitchLink/2/find";
    const string Offer = "SwitchLink/2/host/";
    static readonly IPAddress Group = IPAddress.Parse("239.255.83.76");
    internal sealed class Path {
        internal readonly IPAddress Address, Mask, Broadcast;
        internal readonly string Name;
        internal Path(IPAddress ip, IPAddress mask, string name) {
            Address = ip; Mask = mask; Name = name;
            byte[] b = ip.GetAddressBytes(), m = mask.GetAddressBytes();
            for(int i=0;i<4;i++) b[i] |= (byte)~m[i];
            Broadcast = new IPAddress(b);
        }
        internal bool Contains(IPAddress ip) {
            if(ip.AddressFamily != AddressFamily.InterNetwork || ip.Equals(Broadcast)) return false;
            byte[] a = Address.GetAddressBytes(), b = ip.GetAddressBytes(), m = Mask.GetAddressBytes();
            for(int i=0;i<4;i++) if(((a[i]^b[i]) & m[i]) != 0) return false;
            return true;
        }
    }
    internal static bool Local(IPAddress ip) {
        byte[] b = ip.GetAddressBytes();
        return b.Length==4 && (b[0]==10 || b[0]==192 && b[1]==168 ||
            b[0]==172 && b[1]>=16 && b[1]<=31);
    }
    static List<Path> Adapters() {
        var paths = new List<Path>();
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()) {
            if(nic.OperationalStatus!=OperationalStatus.Up ||
               nic.NetworkInterfaceType==NetworkInterfaceType.Loopback ||
               nic.NetworkInterfaceType==NetworkInterfaceType.Tunnel ||
               nic.NetworkInterfaceType==NetworkInterfaceType.Ppp) continue;
            try {
                foreach(var entry in nic.GetIPProperties().UnicastAddresses) {
                    if(!Local(entry.Address)) continue;
                    var mask = entry.IPv4Mask;
                    if(mask==null || mask.Equals(IPAddress.Any) || mask.GetAddressBytes()[3]>=254) continue;
                    paths.Add(new Path(entry.Address,mask,nic.Name));
                }
            } catch(NetworkInformationException) {}
        }
        return paths;
    }
    internal static bool Match(string msg, string expected) {
        if(msg.Length!=Offer.Length+64 || !msg.StartsWith(Offer,StringComparison.Ordinal)) return false;
        string id = msg.Substring(Offer.Length);
        return (expected.Length==0 || expected==id) && id.All(Uri.IsHexDigit);
    }
    internal bool Accepts(IPAddress peer) {
        return paths.Any(p=>p.Contains(peer) && ((Local(p.Address) && Local(peer)) || (IPAddress.IsLoopback(p.Address) && IPAddress.IsLoopback(peer)))) && !paths.Any(p=>p.Address.Equals(peer));
    }
    readonly List<Path> paths;
    readonly Dictionary<Path,UdpClient> senders = new Dictionary<Path,UdpClient>();
    readonly List<UdpClient> sockets = new List<UdpClient>();
    readonly bool host;
    readonly string id;
    readonly byte[] packet;
    public string Problem = "";
    public string Networks {get {return string.Join(", ",paths.Select(p=>p.Name).Distinct());}}
    public Lan(bool server,string identity) : this(server,identity,Adapters(),Port,PcPort) {}
    readonly int destination;
    internal Lan(bool server,string identity,List<Path> routes,int hostPort,int pcPort) {
        host = server; id = identity; paths = routes;
        destination = host ? pcPort : hostPort;
        packet = Encoding.ASCII.GetBytes(host ? Offer+identity : Query);
        UdpClient receiver = null;
        try {
            receiver = new UdpClient(host ? hostPort : pcPort);
            sockets.Add(receiver);
        } catch(SocketException e) {Problem="UDP: "+e.SocketErrorCode;}
        foreach(var path in paths) {
            if(receiver!=null) {
                try {receiver.JoinMulticastGroup(Group,path.Address);}
                catch(SocketException) {} // Directed broadcast still works.
            }
            try {
                var socket = new UdpClient(new IPEndPoint(path.Address,0));
                sockets.Add(socket);
                socket.EnableBroadcast = true;
                socket.Ttl = 1;
                senders.Add(path,socket);
                socket.Client.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastInterface,path.Address.GetAddressBytes());
                socket.Client.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastTimeToLive,1);
            } catch(SocketException e) {if(senders.Count==0) Problem="UDP: "+e.SocketErrorCode;}
        }
        if(paths.Count==0) Problem="Нет активной домашней сети IPv4";
    }
    bool Send(UdpClient socket,IPEndPoint end) {
        try {socket.Send(packet,packet.Length,end);return true;}
        catch(SocketException) {return false;}
    }
    public void Announce() {
        bool sent=false;
        foreach(var pair in senders) {
            sent |= Send(pair.Value,new IPEndPoint(pair.Key.Broadcast,destination));
            if(IPAddress.IsLoopback(pair.Key.Address)) continue;
            sent |= Send(pair.Value,new IPEndPoint(Group,destination));
            sent |= Send(pair.Value,new IPEndPoint(IPAddress.Broadcast,destination));
        }
        if(!sent && Problem=="") Problem="Не удалось отправить запрос по сети";
    }
    public IPAddress Poll() {
        foreach(var socket in sockets) {
            try {
                for(int i=0;i<16 && socket.Client.Poll(0,SelectMode.SelectRead);i++) {
                    var peer=new IPEndPoint(IPAddress.Any,0);
                    byte[] data=socket.Receive(ref peer);
                    if(data.Length>128 || !Accepts(peer.Address)) continue;
                    string msg=Encoding.ASCII.GetString(data);
                    if(host && msg==Query) Send(socket,peer);
                    if(!host && Match(msg,id)) return peer.Address;
                }
            } catch(SocketException e) {if(e.SocketErrorCode!=SocketError.ConnectionReset) Problem="UDP: "+e.SocketErrorCode;}
        }
        return null;
    }
    public void Dispose() {foreach(var socket in sockets) socket.Close();}
}
