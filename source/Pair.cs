using System.Linq;
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Windows.Forms;
using System.Threading;
partial class Link {
 static string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SwitchLink");
 static string config=Path.Combine(folder,"pair.dat");
 string fingerprint="",token="";
 bool paired, pairedHost;
 IPAddress saved;
 byte[] Protect(byte[] bytes){return ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser);}
 byte[] Unprotect(byte[] bytes){return ProtectedData.Unprotect(bytes,null,DataProtectionScope.CurrentUser);}
 void Save(bool server){
  Invoke(new Action(()=>{
   Directory.CreateDirectory(folder);
   var data=string.Join("\n",server?"host":"client",saved==null?"":saved.ToString(),fingerprint,token,display.SelectedIndex.ToString(),key.SelectedIndex.ToString(),size.SelectedIndex.ToString());
   File.WriteAllBytes(config,Protect(System.Text.Encoding.UTF8.GetBytes(data)));
   paired=true;pairedHost=server;
  }));
 }
 void Restore(){
  if(!File.Exists(config))return;
  try{
   var data=System.Text.Encoding.UTF8.GetString(Unprotect(File.ReadAllBytes(config))).Split('\n');
   IPAddress.TryParse(data[1],out saved);fingerprint=data[2];token=data[3];
   display.SelectedIndex=Math.Min(display.Items.Count-1,int.Parse(data[4]));
   key.SelectedIndex=int.Parse(data[5]);size.SelectedIndex=int.Parse(data[6]);
   paired=true;pairedHost=data[0]=="host";
  }catch{paired=false;fingerprint="";token="";}
 }
 X509Certificate2 Identity(){
  Directory.CreateDirectory(folder);
  string path=Path.Combine(folder,"identity.dat");
  if(paired)return new X509Certificate2(Unprotect(File.ReadAllBytes(path)));
  using(var rsa=RSA.Create()){
   rsa.KeySize=2048;
   var req=new CertificateRequest("CN=SwitchLink",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
   using(var tmp=req.CreateSelfSigned(DateTimeOffset.Now.AddMinutes(-5),DateTimeOffset.Now.AddYears(5))){
    var bytes=tmp.Export(X509ContentType.Pfx);
    File.WriteAllBytes(path,Protect(bytes));return new X509Certificate2(bytes);
   }
  }
 }
 void Pair() {
  const string invalid="Устройства сохранили разные пары. Сбрось пару на обоих в настройках.";
  if(server) {
   byte[] auth=read.ReadBytes(32);
   if(auth.Length!=32)throw new EndOfStreamException();
   if(paired?Convert.ToBase64String(auth)!=token:auth.Any(b=>b!=0)) {
    write.Write((byte)0);
    throw new InvalidDataException(invalid);
   }
   if(!paired) {
    byte[] secret=new byte[32];
    using(var rng=RandomNumberGenerator.Create())rng.GetBytes(secret);
    token=Convert.ToBase64String(secret);
    Save(true);
   }
   write.Write((byte)1);write.Write(Convert.FromBase64String(token));
  } else {
   write.Write(paired?Convert.FromBase64String(token):new byte[32]);
   if(read.ReadByte()!=1)throw new InvalidDataException(invalid);
   var secret=read.ReadBytes(32);
   if(secret.Length!=32)throw new EndOfStreamException();
   token=Convert.ToBase64String(secret);Save(false);
  }
 }
}
