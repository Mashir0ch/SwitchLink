using System;
using System.Net;
using System.Linq;
using System.IO;
using System.Runtime.Serialization;
partial class Link{
 static void Test(bool ok){if(!ok)throw new Exception();}
 public static void Check(){
  Test(Local(IPAddress.Parse("192.168.1.40"))&&!Local(IPAddress.Parse("8.8.8.8")));
  var x=(Link)FormatterServices.GetUninitializedObject(typeof(Link));
  GC.SuppressFinalize(x);var m=new MemoryStream();x.write=new BinaryWriter(m);
  x.Send(1,1280);x.Send(5,-40,79);x.Send(7,3,0,new byte[]{1,2,3});x.Send(0);
  m.Position=0;var r=new BinaryReader(m);
  foreach(var n in new[]{1,1280,0,5,-40,79,7,3,0})Test(r.ReadInt32()==n);
  Test(r.ReadBytes(3).Last()==3&&r.ReadInt32()==0);
  Console.WriteLine("protocol OK");
  var secret=Guid.NewGuid().ToByteArray();Test(x.Unprotect(x.Protect(secret)).SequenceEqual(secret));Console.WriteLine("protect OK");
 }
}
class Run{static void Main(){Link.Check();}}
