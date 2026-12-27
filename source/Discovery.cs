using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
partial class Link {
 const string Probe="SWITCHLINK-01";
 void Advertise(string id){
  Task.Run(()=>{
   try{
    using(var u=new UdpClient(Port)){
     u.Client.ReceiveTimeout=1000;
     var peer=new IPEndPoint(IPAddress.Any,0);
     byte[] reply=Encoding.ASCII.GetBytes(Probe+id);
     while(socket==null&&listener.Server!=null){
      try{
       var data=u.Receive(ref peer);
       if(Local(peer.Address)&&Encoding.ASCII.GetString(data)==Probe)u.Send(reply,reply.Length,peer);
      }catch(SocketException){}
     }
    }
   }catch(SocketException){}
  });
 }
 IPAddress Discover(){
  try{
   using(var u=new UdpClient(0)){
    u.EnableBroadcast=true;u.Client.ReceiveTimeout=400;
    var request=Encoding.ASCII.GetBytes(Probe);
    var peer=new IPEndPoint(IPAddress.Any,0);
    for(int i=0;i<4;i++){
     u.Send(request,request.Length,new IPEndPoint(IPAddress.Broadcast,Port));
     try{
      var msg=Encoding.ASCII.GetString(u.Receive(ref peer));
      if(Local(peer.Address)&&msg.StartsWith(Probe)&&msg.Length==Probe.Length+64&&(!paired||msg==Probe+fingerprint)){
       string found=peer.Address.ToString();
       Invoke(new Action(()=>ip.Text=found));return peer.Address;
      }
     }catch(SocketException){}
    }
   }
  }catch(SocketException){}
  return null;
 }
}
