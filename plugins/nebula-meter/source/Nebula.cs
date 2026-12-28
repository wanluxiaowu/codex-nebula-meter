using System;
using System.Net;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Globalization;
using D=System.Collections.Generic.Dictionary<string,object>;
sealed class HttpFailure:Exception {
 public readonly int Code; public readonly string Retry;
 public HttpFailure(int code,string retry){Code=code;Retry=retry;}
}
// A manual refresh may skip normal scheduling but never a server cooldown.
sealed class Channel {
 DateTime next,blocked;
 int failures,slowdown;
 string error="";
 readonly string file;
 public Channel(string path=null){
  file=path;
  if(file!=null)try{
   DateTime until;
   if(File.Exists(file) && DateTime.TryParseExact(File.ReadAllText(file),"o",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out until) && until>DateTime.UtcNow){blocked=until;error="请求受限";next=blocked;slowdown=1;}
  }catch(IOException){}catch(UnauthorizedAccessException){}
 }
 public Channel Copy(){return (Channel)MemberwiseClone();}
 public bool Due(DateTime now,bool force){return now>=blocked && (force || now>=next);}
 public bool Cooling {get{return DateTime.UtcNow<blocked;}}
 public string Countdown(DateTime now){
  if(blocked<=now)return "";
  long left=(long)Math.Ceiling((blocked-now).TotalSeconds);
  return (left/60).ToString("00")+":"+(left%60).ToString("00");
 }
 public string Error {get{
  if(error=="" || next<=DateTime.UtcNow)return error;
  var local=next.ToLocalTime();return error+"，"+local.ToString(local.Date==DateTime.Today?"HH:mm:ss":"MM-dd HH:mm")+" 重试";
 }}
 public static string Explain(Exception ex){
  var http=ex as HttpFailure;
  if(http!=null)return (http.Code==429?"请求受限 ":http.Code>=500?"服务异常 ":http.Code==401 || http.Code==403?"授权失败 ":"")+"HTTP "+http.Code;
  var net=ex as WebException;
  if(net==null)return ex is IOException?"读取中断":"响应异常";
  switch(net.Status){
   case WebExceptionStatus.Timeout:return "请求超时";
   case WebExceptionStatus.NameResolutionFailure:case WebExceptionStatus.ProxyNameResolutionFailure:return "域名解析失败";
   case WebExceptionStatus.ConnectFailure:return "连接失败";
   case WebExceptionStatus.TrustFailure:case WebExceptionStatus.SecureChannelFailure:return "TLS 连接失败";
   case WebExceptionStatus.ReceiveFailure:case WebExceptionStatus.SendFailure:case WebExceptionStatus.ConnectionClosed:case WebExceptionStatus.KeepAliveFailure:return "连接中断";
   default:return "网络异常 ("+net.Status+")";
  }
 }
 public void Success(DateTime now,int seconds,bool adaptive=false){
  failures=0;error="";
  if(adaptive && slowdown>0){seconds*=1<<slowdown;slowdown--;}
  next=now.AddSeconds(seconds);
 }
 public void Fail(Exception ex,DateTime now,int minimumFallback=0){
  var http=ex as HttpFailure;
  bool transient=ex is WebException || ex is IOException || (http!=null && (http.Code>=500 || http.Code==408));
  failures=Math.Min(6,failures+1);
  next=now.AddSeconds(Math.Min(240,(transient?10:30)*(1<<(failures-1))));
  error=Explain(ex);
  if(http==null)return;
  if(http.Code==429)slowdown=Math.Min(2,slowdown+1);
  DateTime until;long seconds;
  if(long.TryParse(http.Retry,NumberStyles.None,CultureInfo.InvariantCulture,out seconds) && seconds>0)
   until=seconds>=(DateTime.MaxValue-now).TotalSeconds?DateTime.MaxValue:now.AddSeconds(seconds);
  else if(!DateTime.TryParseExact(http.Retry,"R",CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out until) || until<=now){
   if(http.Code!=429)return;
   int fallback=minimumFallback*(1<<(slowdown-1));
   until=now.AddSeconds(Math.Max(Math.Max(120,fallback),(next-now).TotalSeconds));
  }
  blocked=next=until;
  if(file!=null)try{Directory.CreateDirectory(Path.GetDirectoryName(file));File.WriteAllText(file,until.ToString("o",CultureInfo.InvariantCulture));}catch(IOException){}catch(UnauthorizedAccessException){}
 }
}
partial class Api {
 public Channel Log=new Channel(),Usage=new Channel(),Account=new Channel();
 public static Api Live(){return new Api{Log=new Channel(Path.Combine(Dir,"log.retry")),Usage=new Channel(Path.Combine(Dir,"usage.retry")),Account=new Channel(Path.Combine(Dir,"account.retry"))};}
 public Api Copy(){var a=(Api)MemberwiseClone();a.Log=Log.Copy();a.Usage=Usage.Copy();a.Account=Account.Copy();return a;}
 public Func<string,string,long,D> Request=Get;
 public Func<string> ReadToken=UserToken;
 public Action<string> SaveToken=Store;
 public bool AccountMode;
 bool rejected;
 sealed class RejectedToken:Exception {}
 const int BillSeconds=300,AccountSeconds=60;
 // A cold start needs a live bill response to establish the account ID. After
 // that, independent balance/usage probes can wake even a pinned, idle thread.
 bool billPending=true;
 long observedAt;
 public void Observe(long at){
  if(at<=observedAt)return;
  observedAt=at;
  if(LogTime==DateTime.MinValue || at>=new DateTimeOffset(LogTime).ToUnixTimeSeconds())billPending=true;
 }
 public string BillNotice {get{
  var left=Log.Countdown(DateTime.UtcNow);
  if(left!="")return "账单同步冷却中 · "+left;
  if(Log.Error.StartsWith("请求受限"))return "账单等待重试";
  return Log.Error==""?"":"账单："+Log.Error;
 }}
 public bool Due(){var now=DateTime.UtcNow;return (billPending && Log.Due(now,false))||(AccountMode?!rejected && Account.Due(now,false):Usage.Due(now,false));}
 public const decimal Unit=500000m;
 public static readonly string Home=Environment.GetEnvironmentVariable("CODEX_HOME")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
 public static readonly string Dir=State.Root;
 public static string AuthFile {get{return Path.Combine(Dir,"user.bin");}}
 public List<Bill> Bills=new List<Bill>();
 public decimal? BalanceNow,Today,Used,Allowance;
 public long User,Oldest;
 public DateTime LogTime,AccountTime,UsageTime;
 bool showBillStatus;
 string status="正在连接";
 public string Status {
  get{return showBillStatus?BillNotice:status;}
  set{showBillStatus=false;status=value;}
 }
 public string AccountStatus="",KeyId="";
 public bool Limited,Ok;
 public static string Provider(string cfg){
  var section="";string provider=null;var hosts=new Dictionary<string,string>();
  foreach(var s in cfg.Split('\n')){var line=s.Trim();if(line.StartsWith("[")){section=line.Split('#')[0].Trim();continue;}
   var m=Regex.Match(line,"^(model_provider|base_url)\\s*=\\s*[\"']([^\"']+)[\"']\\s*(?:#.*)?$");if(!m.Success)continue;
   if(m.Groups[1].Value=="model_provider" && section=="")provider=m.Groups[2].Value;
   if(m.Groups[1].Value=="base_url")hosts[section]=m.Groups[2].Value;
  }
  string url;if(string.IsNullOrEmpty(provider)||!hosts.TryGetValue("[model_providers."+provider+"]",out url))return null;
  return Regex.IsMatch(url,@"^https://apinebula\.cc(/v1)?/?$")?provider:null;
 }
 public static decimal? Calibrated(decimal? initial,decimal? start,decimal? now){return now>=start?initial-(now-start):null;}
 public static decimal? Balance(D data){return data.Get("user_quota")==null?(decimal?)null:data.N("user_quota")/Unit;}
 public static bool ValidToken(string value){
  return value!=null && value.Length>=12 && value.Length<=2048 && !value.StartsWith("sk-",StringComparison.OrdinalIgnoreCase) && value.All(c=>c>='!' && c<='~');
 }
 public static void Clear(){File.Delete(AuthFile);}
 static void Store(string token){
  Directory.CreateDirectory(Dir);
  State.Atomic(AuthFile,ProtectedData.Protect(Encoding.UTF8.GetBytes(token),null,DataProtectionScope.CurrentUser));
 }
 static string UserToken(){return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(AuthFile),null,DataProtectionScope.CurrentUser));}
 static D Get(string path,string key,long user=0){
  var req=(HttpWebRequest)WebRequest.Create("https://apinebula.cc"+path);
  req.Timeout=18000;req.ReadWriteTimeout=18000;req.AllowAutoRedirect=false;req.Method="GET";
  req.AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate;
  req.UserAgent="NebulaMeter/1.1.3";req.Headers["Authorization"]="Bearer "+key;
  if(user>0)req.Headers["New-Api-User"]=user.ToString();
  HttpWebResponse response;
  try{response=(HttpWebResponse)req.GetResponse();}
  catch(WebException ex){
   using(var failed=ex.Response as HttpWebResponse){
    if(failed==null)throw;
    throw new HttpFailure((int)failed.StatusCode,failed.Headers["Retry-After"]);
   }
  }
  using(var r=response){
   if(r.StatusCode!=HttpStatusCode.OK || !r.ContentType.Contains("json"))throw new InvalidDataException();
   using(var reader=new StreamReader(r.GetResponseStream(),Encoding.UTF8)){
    return ValidateReply(path,Json.Parse(reader.ReadToEnd()));
   }
  }
 }
 public static D ValidateReply(string path,D data){
  if(object.Equals(data.Get("success"),false)){
   var msg=data.S("message").ToLowerInvariant();
   if(path=="/api/user/self" && msg.Contains("token") && (msg.Contains("无效") || msg.Contains("失效") || msg.Contains("过期") || msg.Contains("invalid") || msg.Contains("expired")))throw new RejectedToken();
   throw new InvalidDataException();
  }
  return data;
 }
 public void Logs(D data){
  var rows=data.Get("data") as System.Collections.IList; if(rows==null)throw new InvalidDataException();
  var list=new List<Bill>();long owner=0;
  foreach(D d in rows){
   if(d.N("type")!=2 || d.Get("quota")==null)continue;
   var extra=d.S("other");D other=null;
   if(extra.StartsWith("{")){try{other=Json.Parse(extra);}catch(ArgumentException){}}
   var b=new Bill{Model=d.S("model_name"),At=d.N("created_at"),Input=d.N("prompt_tokens"),Output=d.N("completion_tokens"),Cached=other.N("cache_tokens"),Quota=d.N("quota")};
   if(d.N("user_id")<=0)owner=-1;else if(owner==0)owner=d.N("user_id");else if(owner!=d.N("user_id"))owner=-1;
   list.Add(b);
  }
  Bills=Merge(Bills,list);User=owner;UpdateDay();LogTime=DateTime.Now;CachedLog=false;
 }
 public string Sync(bool force,string candidate=null){
  return SyncCore(force,candidate,false);
 }
 public void WarmStart(){SyncCore(false,null,true);}
 string SyncCore(bool force,string candidate,bool cacheOnly){
  ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
  try{
   if(Provider(File.ReadAllText(Path.Combine(Home,"config.toml")))==null){Reset();return Status="请检查 Nebula 地址";}
   string key=Json.Parse(File.ReadAllText(Path.Combine(Home,"auth.json"))).S("OPENAI_API_KEY");
   if(!Regex.IsMatch(key,@"\Ask-[a-zA-Z0-9_-]+\z")){Reset();return Status="未配置 API Key";}
   string id;using(var sha=SHA256.Create())id=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-","").Substring(0,20);
   bool account=File.Exists(AuthFile);
   if(id!=KeyId){OpenCache(Dir,id,account);force=true;}
   if(cacheOnly)return Status=CachedLog?"缓存 · 正在连接":"正在连接";
   var log=LogTime;var usage=UsageTime;var last=AccountTime;
   var result=Refresh(key,force,account,candidate);
   if(log!=LogTime || usage!=UsageTime || last!=AccountTime)SaveCache();
   return result;
  }catch{Reset();return Status="请检查 Codex 配置";}
 }
 public string Refresh(string key,bool force,bool hasUser,string candidate){
  bool verify=candidate!=null;
  if(hasUser!=AccountMode){rejected=false;CachedBalance=false;BalanceNow=Allowance=Used=null;AccountTime=UsageTime=DateTime.MinValue;AccountStatus="";force=true;}
  AccountMode=hasUser;
  bool waiting=AccountStatus.StartsWith("等待账单") && User<=0;
  bool fetched=false;
  bool needBills=verify?User<=0:force || billPending;
  if(needBills && Log.Due(DateTime.UtcNow,force)){
   try{Logs(Request("/api/log/token",key,0));Log.Success(DateTime.UtcNow,BillSeconds,true);billPending=false;fetched=true;}
   catch(Exception ex){billPending=true;Log.Fail(ex,DateTime.UtcNow,BillSeconds);CachedLog=LogTime!=DateTime.MinValue;}
  }
  string result="";
  if(verify || (hasUser && !rejected && Account.Due(DateTime.UtcNow,force || (waiting && User>0)))){
   var previous=BalanceNow;
   result=CheckAccount(candidate);
   if(!fetched && result=="" && BalanceNow<previous)billPending=true;
   if(!verify || result=="" || (hasUser && !Account.Due(DateTime.UtcNow,true)))AccountStatus=result;
  }else if(hasUser && Account.Error!="" && AccountStatus==""){
   AccountStatus="账户："+Account.Error;
  }else if(!hasUser && Usage.Due(DateTime.UtcNow,force)){
   try{
    var d=Request("/api/usage/token/",key,0).Obj("data");if(d.Get("total_used")==null)throw new InvalidDataException();
    decimal newUsed=d.N("total_used")/Unit;
    if(!fetched && newUsed>Used)billPending=true;
    Used=newUsed;UsageTime=DateTime.Now;Limited=object.Equals(d.Get("unlimited_quota"),false);
    Allowance=Limited && d.Get("total_available")!=null?(decimal?)(d.N("total_available")/Unit):null;
    BalanceNow=Balance(d);if(BalanceNow.HasValue)AccountTime=UsageTime;
    CachedBalance=false;Usage.Success(DateTime.UtcNow,120);
   }catch(Exception ex){Usage.Fail(ex,DateTime.UtcNow);}
  }
  if((AccountMode?AccountStatus:Usage.Error)!="" && (BalanceNow.HasValue || Used.HasValue))CachedBalance=true;
  var message=AccountMode?AccountStatus:(Usage.Error==""?"":"用量："+Usage.Error);
  showBillStatus=(message=="" || (User<=0 && AccountMode && message.StartsWith("等待账单"))) && Log.Error!="";
  Ok=message=="" && !showBillStatus;status=Ok?"已连接":message;
  return result;
 }
 string CheckAccount(string candidate){
  if(!Account.Due(DateTime.UtcNow,true))return "账户："+Account.Error;
  string value;
  try{value=candidate??ReadToken();}
  catch{Account.Success(DateTime.UtcNow,120);return "账户授权无法读取，请重新设置";}
  if(!ValidToken(value)){Account.Success(DateTime.UtcNow,120);return "账户令牌格式错误，请重新复制";}
  if(User<=0){Account.Success(DateTime.UtcNow,AccountSeconds);return "等待账单确认账户 ID";}
  decimal quota;
  try{
   var d=Request("/api/user/self",value,User).Obj("data");
   long id,n;
   if(!long.TryParse(Convert.ToString(d.Get("id"),CultureInfo.InvariantCulture),out id) || id!=User || !long.TryParse(Convert.ToString(d.Get("quota"),CultureInfo.InvariantCulture),out n))throw new InvalidDataException();
   quota=n/Unit;
  }catch(RejectedToken){
   if(candidate==null)rejected=true;
   return "系统访问令牌无效";
  }catch(Exception ex){
   Account.Fail(ex,DateTime.UtcNow);
   return ex is InvalidDataException?"账户验证未通过，请检查令牌与账号":"账户："+Account.Error;
  }
  if(candidate!=null){
   try{SaveToken(value);}catch{return "验证通过，但未能保存，请检查本地权限";}
   Used=Allowance=null;UsageTime=DateTime.MinValue;
  }
  rejected=false;CachedBalance=false;AccountMode=true;BalanceNow=quota;AccountTime=DateTime.Now;Account.Success(DateTime.UtcNow,AccountSeconds);return "";
 }
 void Reset(){billPending=true;observedAt=0;rejected=AccountMode=CachedLog=CachedBalance=false;cachePath=null;CacheError="";Oldest=0;Ok=false;AccountStatus="";Bills=new List<Bill>();Used=Today=BalanceNow=Allowance=null;User=0;KeyId="";UsageTime=AccountTime=LogTime=DateTime.MinValue;}
}
