using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using D=System.Collections.Generic.Dictionary<string,object>;
static class Json {
 public static D Parse(string s){return new JavaScriptSerializer{MaxJsonLength=32000000}.Deserialize<D>(s);}
 public static object Get(this D d,string name){object o;return d!=null && d.TryGetValue(name,out o)?o:null;}
 public static D Obj(this D d,string name){return d.Get(name) as D;}
 public static string S(this D d,string name){return d.Get(name) as string??"";}
 public static long N(this D d,string name){return Convert.ToInt64(d.Get(name));}
}
class Call {
 public long At,Input,Output,Cached,Write;
 public string Model;
 public string Key {get{return Model+":"+Input+":"+Output+":"+Cached;}}
}
class Bill:Call { public long Quota; }
class Totals {
 public int Matched,Estimated,Missing;
 public decimal Spent,Extra;
 public long Input,Output,Cached;
 public int Count{get{return Matched+Estimated+Missing;}}
 public string Cost {get{return Count==0 || Missing==Count?"—":(Missing>0?"部分 ":"")+(Estimated>0?"≈":"")+"¥"+(Spent+Extra).ToString("0.0000");}}
}
class Meter {
 public List<Call> Calls=new List<Call>();
 public string Model="";
 string path;
 long offset,last;
 public void Read(string file){
  using(var f=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
   if(path!=file||f.Length<offset){offset=last=0;Model="";Calls.Clear();path=file;}
   if(f.Length==offset)return;
   f.Position=offset;
   // Consume complete lines only. Ignore large tool payloads and conversation text.
   var buffer=new byte[65536];var prefix=new byte[1024];int length=0,n;long position=offset;
   while((n=f.Read(buffer,0,buffer.Length))>0){int start=0;
    for(int i=0;i<n;i++){
     if(buffer[i]!=10)continue;
     Append(buffer,start,i-start,ref prefix,ref length);
     if(length>0 && length<=prefix.Length){
      string head=Encoding.UTF8.GetString(prefix,0,Math.Min(170,length));
      if(head.Contains("\"type\":\"turn_context\"") || (head.Contains("\"type\":\"event_msg\"") && head.Contains("\"type\":\"token_count\""))){
       try{Record(Json.Parse(Encoding.UTF8.GetString(prefix,0,length)));}catch(ArgumentException){}catch(FormatException){}
      }
     }
     offset=position+i+1;length=0;start=i+1;
    }
    Append(buffer,start,n-start,ref prefix,ref length);position+=n;
   }
  }
 }
 static void Append(byte[] b,int start,int n,ref byte[] dest,ref int len){
  if(n==0)return; if(len+n<=1048576){if(len+n>dest.Length)Array.Resize(ref dest,Math.Max(len+n,dest.Length*2));Buffer.BlockCopy(b,start,dest,len,n);}len+=n;
 }
 void Record(D e){
  D p=e.Obj("payload");if(e.S("type")=="turn_context"){Model=p.S("model");return;}
  if(p.S("type")!="token_count")return;
  D info=p.Obj("info"),u=info.Obj("last_token_usage"),total=info.Obj("total_token_usage");
  long value=total.N("total_tokens");if(value<=0||value==last||u==null)return;
  long when=DateTimeOffset.Parse(e.S("timestamp")).ToUnixTimeSeconds();last=value;
  Calls.Add(new Call{At=when,Model=Model,Input=u.N("input_tokens"),Output=u.N("output_tokens"),Cached=u.N("cached_input_tokens"),Write=u.N("cache_write_input_tokens")});
 }
 // Public CODEX prices, 2026-12-23. Used only while an invoice is missing.
 public static decimal? Estimate(Call a){
  decimal p,c,r,w;
  switch(a.Model){
   case "gpt-6.3-astra":p=6.4m;c=32;r=.32m;w=16;break;
   case "gpt-6.2-astra":p=8;c=40;r=.4m;w=20;break;
   case "gpt-6-astra":p=10;c=50;r=1;w=12.5m;break;
   case "gpt-6-sol":p=2;c=10;r=.2m;w=2.5m;break;
   case "gpt-6.1-sol":case "gpt-6.2-sol":p=2;c=10;r=.1m;w=2.5m;break;
   default:return null;
  }
  if(a.Input>272000){p*=2;c*=1.5m;r*=2;w*=2;}
  return (Math.Max(0,a.Input-a.Cached-a.Write)*p+a.Output*c+a.Cached*r+a.Write*w)*.39m/1000000m;
 }
 public Totals Sum(IEnumerable<Bill> items){
  var result=new Totals();var bills=items.ToLookup(x=>x.Key);var local=Calls.ToLookup(x=>x.Key);
  foreach(var a in Calls){
   result.Input+=a.Input;result.Output+=a.Output;result.Cached+=a.Cached;
   var b=bills[a.Key].Where(x=>Math.Abs(x.At-a.At)<=600).Take(2).ToArray();
   if(b.Length==1 && local[a.Key].Count(x=>Math.Abs(x.At-b[0].At)<=600)==1){result.Matched++;result.Spent+=b[0].Quota/Api.Unit;}
   else {decimal? price=Estimate(a);if(price.HasValue){result.Estimated++;result.Extra+=price.Value;}else result.Missing++;}
  }
  return result;
 }
}
