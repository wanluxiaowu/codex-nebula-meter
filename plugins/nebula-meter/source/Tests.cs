using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
class Tests {
 static void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS " +name);}
 static void Main(){
  Check(Api.ValidToken("abcdefghij-1234") && !Api.ValidToken("sk-abcdefghijklm") && !Api.ValidToken("abcdefghij 1234") && !Api.ValidToken("abcdefghij1234\n") && !Api.ValidToken("abcdefghij1234\u200b"),"reject malformed header values before transport");
  var now=new DateTime(2026,12,23,8,0,0,DateTimeKind.Utc);
  var gate=new Channel();gate.Fail(new HttpFailure(429,"1200"),now);
  Check(!gate.Due(now.AddSeconds(1199),true) && gate.Due(now.AddSeconds(1200),false),"manual refresh respects Retry-After seconds");
  var other=new Channel();var independent=other.Copy();other.Success(now,30);
  Check(!gate.Due(now,true) && independent.Due(now,false) && !other.Due(now,false) && other.Due(now.AddSeconds(30),false),"independent channels and snapshots");
  other.Fail(new HttpFailure(429,now.AddMinutes(5).ToString("R")),now);
  Check(!other.Due(now.AddSeconds(299),true) && other.Due(now.AddSeconds(300),false),"HTTP date cooldown");
  other.Fail(new HttpFailure(429,null),now);Check(!other.Due(now.AddSeconds(30),true),"fallback on missing retry header");
  var test=new Api();int writes=0,requests=0,usageRequests=0;string reply=@"{""data"":{""id"":6,""quota"":500000}}";
  test.Request=(path,key,id)=>{
   if(path=="/api/log/token")return Json.Parse(@"{""data"":[{""type"":2,""quota"":12,""user_id"":5}]}");
   if(path=="/api/usage/token/"){usageRequests++;throw new HttpFailure(429,"1200");}
   requests++;return Json.Parse(reply);
  };
  test.SaveToken=x=>{writes++;};test.ReadToken=()=>"bad\nheader-value";
  test.Refresh("demo",true,false,null);
  Check(test.Bills.Count==1 && test.Usage.Error.Contains("429") && usageRequests==1,"log survives usage rate limit");
  test.Refresh("demo",true,false,null);Check(usageRequests==1,"no manual usage retry during cooldown");
  test.Refresh("demo",true,true,null);Check(test.Status.Contains("格式") && requests==0,"bad stored token requires local correction");
  var candidate="example-token-1234";
  Check(test.Refresh("demo",false,true,candidate)!="" && writes==0 && requests==1,"wrong account cannot overwrite existing authorization");
  reply=@"{""data"":{""id"":5}}";Check(test.Refresh("demo",false,true,candidate)!="" && writes==0,"missing quota rejected");
  reply=@"{""data"":{""id"":5,""quota"":500000}}";
  Check(test.Refresh("demo",false,true,candidate)=="" && writes==1 && test.BalanceNow==1 && test.Ok && usageRequests==1,"verified account independent of token usage cooldown");
  test.ReadToken=()=>candidate;test.Usage=new Channel();test.Refresh("demo",true,true,null);
  Check(test.Ok && usageRequests==1,"account mode skips usage even on refresh");
  test.Request=(path,key,id)=>{throw new HttpFailure(429,"1200");};
  Check(test.Refresh("demo",false,true,candidate).Contains("429") && writes==1 && test.BalanceNow==1,"verification rate limit does not overwrite credentials or balance");
  var cooldown=Path.GetTempFileName();
  try{
   var started=DateTime.UtcNow;
   new Channel(cooldown).Fail(new HttpFailure(429,"1200"),started);
   var reopened=new Channel(cooldown);
   Check(!reopened.Due(started.AddSeconds(1199),true) && reopened.Due(started.AddSeconds(1200),false),"restart preserves rate limit");
   Check(test.Refresh("demo",false,true,candidate).Contains("429") && writes==1,"verification cannot skip cooldown");
  }finally{File.Delete(cooldown);}
  var link=new LinkState();
  Check(!link.Tick(0,false),"idle without a Codex window");
  Check(link.Tick(12,false),"opening Codex launches the capsule");
  Check(!link.Tick(12,true),"only one instance per window");
  Check(!link.Tick(12,false),"manual exit lasts until Codex closes");
  Check(!link.Tick(0,false) && link.Tick(12,false),"reopen after closing, even with recycled handle");
  Check(!link.Tick(24,true) && link.Tick(24,false),"wait for previous instance when host changes");
  link.StartFailed();Check(link.Tick(24,false),"retry if process launch failed");
  var prefs=new Preferences();Check(prefs.Thread=="","new installations follow activity");
  var files=new List<ThreadFile>{new ThreadFile{Id="recent"},new ThreadFile{Id="pinned"}};
  Check(ThreadFile.Select(files,"").Id=="recent" && ThreadFile.Select(files,"pinned").Id=="pinned","auto and pinned selection");
  files.Insert(0,new ThreadFile{Id="new"});
  Check(ThreadFile.Select(files,"").Id=="new" && ThreadFile.Select(files,"missing")==null,"switch when new conversation starts, never substitute a missing pin");
  string file=Path.GetTempFileName();
  try{
   var usage="{\"input_tokens\":37944,\"output_tokens\":574,\"cached_input_tokens\":29440,\"total_tokens\":38518}";
   var line="{\"timestamp\":\"2026-12-23T07:01:21.188Z\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{\"last_token_usage\":"+usage+",\"total_token_usage\":"+usage+"}}}";
   File.WriteAllText(file,"{\"type\":\"turn_context\",\"payload\":{\"model\":\"gpt-6.3-astra\"}}\n"+line+"\n"+line+"\n"+line.Substring(0,40));
   var m=new Meter();m.Read(file);m.Read(file);Check(m.Calls.Count==1,"duplicate event and partial line");
   File.AppendAllText(file,line.Substring(40).Replace("38518}","77036}")+"\n");m.Read(file);Check(m.Calls.Count==2,"incremental append");
   var a=m.Calls[0];m.Calls.RemoveAt(1); Check(a.Output==574 && a.Cached==29440,"token fields");
   var b=new Bill{At=a.At-3, Input=a.Input,Output=a.Output,Cached=a.Cached,Model=a.Model, Quota=16032};
   var c=new Bill{At=a.At-4, Input=a.Input,Output=a.Output,Cached=3,Model=a.Model,Quota=90};
   var d=new Bill{At=a.At+4000, Input=a.Input,Output=a.Output,Cached=a.Cached,Model=a.Model,Quota=100};
   var t=m.Sum(new[]{b,c,d});Check(t.Matched==1 && t.Spent==0.032064m,"match by model, time and tokens, not account delta");
   Check(m.Sum(new[]{c,d}).Matched==0,"foreign charges excluded");
   Check(m.Sum(new[]{b,b}).Matched==0,"ambiguous rows rejected");
   m.Calls.Add(a);Check(m.Sum(new[]{b}).Matched<=1,"never double count one bill");
   Check(Math.Abs(Meter.Estimate(a).Value-0.032064m)<0.000002m,"cache discounted, reasoning not double counted");
   Check(!Meter.Estimate(new Call{Model="unknown"}).HasValue,"unknown price not invented");
   Check(Api.Provider("model_provider = \"codex\"\n[model_providers.codex]\nbase_url = \"https://apinebula.cc/v1\"") != null,"verified host");
   Check(Api.Provider("model_provider = \"codex\"\n[model_providers.codex]\nbase_url = \"https://apinebula.cc.fake/v1\"")==null,"reject other provider");
   Check(Api.Balance(Json.Parse("{\"total_available\":5000000,\"unlimited_quota\":true}"))==null,"do not report token allowance as account");
   Check(Api.Balance(Json.Parse("{\"user_quota\":5000000}"))==10m,"account conversion");
   var api=new Api();api.Logs(Json.Parse(@"{""data"":[{""type"":2,""quota"":5000,""other"":""{\""cache_tokens\"":314}"",""created_at"":123,""user_id"":5},{""type"":1,""quota"":5000}]}"));
   Check(api.Bills.Count==1 && api.Bills[0].Cached==314 && api.Today==0 && api.User==5,"production list schema and only usage charges");
   Check(Api.Calibrated(100m,12m,13.25m)==98.75m,"balance roll forward");
   Check(!Api.Calibrated(100m,12m,1m).HasValue,"reject reset counter");
  }finally{File.Delete(file);}
 }
}
