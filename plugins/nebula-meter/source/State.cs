using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

// AppData\Local can be virtualized for a Codex child but not a Startup shortcut.
static class State {
 public static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex","nebula-meter");
 public static string Warning="";
 public static void Prepare(){
  var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
  try{
   Migrate(Root,Path.Combine(local,"NebulaMeter"),
    Path.Combine(local,@"Packages\OpenAI.Codex_2p2nqsd0c76g0\LocalCache\Local\NebulaMeter"));
  }catch(Exception){Warning="旧设置未完全迁移，请检查本机数据目录权限";}
 }
 public static void Migrate(string dest,params string[] roots){
  Directory.CreateDirectory(dest);
  var marker=Path.Combine(dest,"migration-v1.done");
  if(File.Exists(marker))return;
  foreach(var name in new[]{"settings.json","user.bin","log.retry","usage.retry","account.retry"}){
   var target=Path.Combine(dest,name);
   if(File.Exists(target))continue;
   var available=roots.Select(r=>Path.Combine(r,name)).Where(File.Exists).Where(f=>new FileInfo(f).Length>0);
   var source=name.EndsWith(".retry")?available.OrderByDescending(Deadline).FirstOrDefault():
    available.OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
   if(source!=null)Atomic(target,File.ReadAllBytes(source)); // copy DPAPI ciphertext as-is
  }
  Atomic(marker,new byte[]{1});
 }
 static DateTime Deadline(string file){
  DateTime d;return DateTime.TryParseExact(File.ReadAllText(file),"o",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out d)?d:DateTime.MinValue;
 }
 public static void Atomic(string file,byte[] data){
  Directory.CreateDirectory(Path.GetDirectoryName(file));
  string tmp=file+"."+Guid.NewGuid()+".tmp";
  try{
   File.WriteAllBytes(tmp,data);
   if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);
  }finally{if(File.Exists(tmp))File.Delete(tmp);}
 }
}

partial class Api {
 const int MaxRows=50000;
 string cachePath;
 public bool CachedLog,CachedBalance;
 public string CacheError="";
 // No stable request ID is shared with Codex. Merge by native second and matching
 // tuple, keeping the maximum multiplicity so duplicate rows stay ambiguous.
 static List<Bill> Merge(List<Bill> previous,List<Bill> fresh){
  var remaining=fresh.GroupBy(x=>new{x.At,x.Key}).ToDictionary(g=>g.Key,g=>g.Count());
  var all=new List<Bill>(fresh);
  foreach(var b in previous){
   var k=new{b.At,b.Key};int n;
   if(remaining.TryGetValue(k,out n) && n>0)remaining[k]=n-1;
   else all.Add(b);
  }
  var ordered=all.OrderByDescending(x=>x.At).ToList();
  if(ordered.Count>MaxRows){
   long cutoff=ordered[MaxRows].At;
   ordered.RemoveAll(x=>x.At<=cutoff); // never split an ambiguous timestamp
  }
  return ordered;
 }
 static long StampOfAuth(){return File.Exists(AuthFile)?File.GetLastWriteTimeUtc(AuthFile).Ticks:0;}
 static void WriteAmount(BinaryWriter w,decimal? value){w.Write(value.HasValue);if(value.HasValue)w.Write(value.Value);}
 static decimal? ReadAmount(BinaryReader r){return r.ReadBoolean()?(decimal?)r.ReadDecimal():null;}
 // Cache is opt-in for live instances only. It never contains a credential, user ID or conversation text.
 public void SaveCache(){
  if(cachePath==null)return;
  try{
   using(var data=new MemoryStream()){
    using(var w=new BinaryWriter(new GZipStream(data,CompressionMode.Compress,true))){
     w.Write(1);w.Write(LogTime.ToBinary());w.Write(AccountMode);w.Write(AccountMode?StampOfAuth():0L);
     w.Write(AccountTime.ToBinary());w.Write(UsageTime.ToBinary());
     WriteAmount(w,BalanceNow);WriteAmount(w,Used);WriteAmount(w,Allowance);
     w.Write(Bills.Count);
     foreach(var b in Bills){w.Write(b.At);w.Write(b.Model??"");w.Write(b.Input);w.Write(b.Output);w.Write(b.Cached);w.Write(b.Quota);}
    }
    State.Atomic(cachePath,ProtectedData.Protect(data.ToArray(),Encoding.UTF8.GetBytes(KeyId),DataProtectionScope.CurrentUser));
   }
   CacheError="";
  }catch(Exception){CacheError="缓存未保存，本次同步仍有效";}
 }
 public void OpenCache(string dir,string id,bool account){
  Reset();KeyId=id;AccountMode=account;cachePath=Path.Combine(dir,"bills-"+id+".cache");
  if(!File.Exists(cachePath))return;
  try{
   var data=ProtectedData.Unprotect(File.ReadAllBytes(cachePath),Encoding.UTF8.GetBytes(id),DataProtectionScope.CurrentUser);
   using(var r=new BinaryReader(new GZipStream(new MemoryStream(data),CompressionMode.Decompress))){
    if(r.ReadInt32()!=1)throw new InvalidDataException();
    var log=DateTime.FromBinary(r.ReadInt64());bool mode=r.ReadBoolean();long stamp=r.ReadInt64();
    var at=DateTime.FromBinary(r.ReadInt64());var ut=DateTime.FromBinary(r.ReadInt64());
    var balance=ReadAmount(r);var used=ReadAmount(r);var allowance=ReadAmount(r);
    int count=r.ReadInt32();if(count<0 || count>MaxRows)throw new InvalidDataException();
    var rows=new List<Bill>();
    for(int i=0;i<count;i++)rows.Add(new Bill{At=r.ReadInt64(),Model=r.ReadString(),Input=r.ReadInt64(),Output=r.ReadInt64(),Cached=r.ReadInt64(),Quota=r.ReadInt64()});
    if(mode==account && (!mode || (stamp!=0 && stamp==StampOfAuth()))){
     AccountTime=at;UsageTime=ut;Used=used;BalanceNow=balance;Allowance=allowance;CachedBalance=balance.HasValue||used.HasValue;
    }
    Bills=rows;LogTime=log;CachedLog=log!=DateTime.MinValue;
    if(CachedLog)UpdateDay();
   }
  }catch(Exception){CacheError="本地缓存不可用，等待重新同步";}
 }
 public void UpdateDay(){
  var midnight=new DateTimeOffset(DateTime.Today).ToUnixTimeSeconds();
  Today=Bills.Where(b=>b.At>=midnight).Sum(b=>b.Quota/Unit);
  Oldest=Bills.Count==0?long.MaxValue:Bills[Bills.Count-1].At;
 }
}
