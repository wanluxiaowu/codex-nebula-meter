using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using Brushes=System.Windows.Media.Brushes;
[assembly:System.Reflection.AssemblyVersion("1.1.3.0")]
[assembly:System.Reflection.AssemblyFileVersion("1.1.3.0")]
class Preferences {
 public string Thread="",Theme="系统",KeyId="";
 public decimal? Initial,Used;
 public double X=170,Y=53;
 public decimal Warning=10;
 public static string FileName{get{return Path.Combine(Api.Dir,"settings.json");}}
 public static Preferences Read(){try{return new JavaScriptSerializer().Deserialize<Preferences>(File.ReadAllText(FileName))??new Preferences();}catch{return new Preferences();}}
 public void Save(){try{Directory.CreateDirectory(Api.Dir);State.Atomic(FileName,Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(this)));}catch{MessageBox.Show("无法保存偏好，请检查本地目录权限。");}}
}
class ThreadFile {
 public string Id,Name,PathName;
 public override string ToString(){return Name;}
 public static ThreadFile Select(List<ThreadFile> files,string pinned){
  return files.FirstOrDefault(x=>string.IsNullOrEmpty(pinned)||x.Id==pinned);
 }
 public static List<ThreadFile> List(){
  var names=new Dictionary<string,string>();string index=Path.Combine(Api.Home,"session_index.jsonl");
  if(File.Exists(index))using(var s=new StreamReader(new FileStream(index,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))){
   string line;while((line=s.ReadLine())!=null){try{var d=Json.Parse(line);var name=d.S("thread_name").Replace('\n',' ').Trim();if(name.Length>24)name=name.Substring(0,23)+"…";names[d.S("id")]=name;}catch{}}
  }
  var result=new List<ThreadFile>();
  foreach(var file in new DirectoryInfo(Path.Combine(Api.Home,"sessions")).EnumerateFiles("rollout-*.jsonl",SearchOption.AllDirectories).OrderByDescending(f=>f.LastWriteTimeUtc)){
   var stem=Path.GetFileNameWithoutExtension(file.Name);if(stem.Length<36)continue;string id=stem.Substring(stem.Length-36);Guid g;if(!Guid.TryParse(id,out g))continue;
   string name; if(!names.TryGetValue(id,out name)||name=="")name=file.LastWriteTime.ToString("MM-dd HH:mm");
   result.Add(new ThreadFile{Id=id,Name=name+"  ·  "+id.Substring(30),PathName=file.FullName});
  }return result;
 }
}
class Host {
 [StructLayout(LayoutKind.Sequential)]public struct RectI{public int Left,Top,Right,Bottom;}
 [DllImport("user32.dll")]public static extern bool GetWindowRect(IntPtr h,out RectI rect);
 [DllImport("user32.dll")]public static extern bool IsWindow(IntPtr h);
 [DllImport("user32.dll")]public static extern bool IsIconic(IntPtr h);
 [DllImport("user32.dll")]public static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")]public static extern uint GetDpiForWindow(IntPtr h);
 [DllImport("user32.dll")]static extern bool IsWindowVisible(IntPtr h);
 public static bool Open(IntPtr h){return h!=IntPtr.Zero && IsWindow(h) && (IsWindowVisible(h)||IsIconic(h));}
 public static IntPtr Find(){
  var found=IntPtr.Zero;
  foreach(string n in new[]{"ChatGPT","Codex"})foreach(var p in Process.GetProcessesByName(n))using(p){try{
   var h=p.MainWindowHandle;if(!Open(h))continue;
   if(n=="ChatGPT" && p.MainModule.FileName.IndexOf("OpenAI.Codex_",StringComparison.OrdinalIgnoreCase)<0)continue;
   found=h;if(h==GetForegroundWindow())return h;
  }catch{}}
  return found;
 }
}
class Widget:Window {
 Preferences pref;Api api;Meter meter=new Meter();Totals total=new Totals();
 List<ThreadFile> threads=new List<ThreadFile>(); ThreadFile active;
 IntPtr host; WindowInteropHelper handle;
 Border frame,body;StackPanel content; TextBlock balance,cost,indicator,arrow;
 bool dark,expanded,settings,busy,reading,dragged,preview;
 string fg,sub,bg,border,soft,accent,muted;string localError="";
 DateTime next=DateTime.MinValue,nextList=DateTime.MinValue;
 Point down;double dx,dy;bool moving;
 DispatcherTimer timer; ComboBox selector;
 static Brush ColorOf(string s){return (Brush)new BrushConverter().ConvertFromString(s);}
 static Thickness Pad(double h,double v){return new Thickness(h,v,h,v);}
 TextBlock Text(string value,double size,string color,bool bold=false){return new TextBlock{Text=value,Foreground=ColorOf(color),FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};}
 Border Box(UIElement child,string fill,double radius,Thickness padding){return new Border{Child=child,Background=ColorOf(fill),CornerRadius=new CornerRadius(radius),Padding=padding};}
 Border ActionButton(string title,Action fn,bool primary=false){
  var text=Text(title,12,primary?bg:fg,true);text.HorizontalAlignment=HorizontalAlignment.Center;
  var b=Box(text,primary?fg:soft,8,Pad(10,7));b.Cursor=Cursors.Hand;b.Focusable=true;
  b.MouseEnter+=(s,e)=>b.Opacity=.72;b.MouseLeave+=(s,e)=>b.Opacity=1;
  b.MouseLeftButtonUp+=(s,e)=>{e.Handled=true;fn();};b.KeyDown+=(s,e)=>{if(e.Key==Key.Enter||e.Key==Key.Space){e.Handled=true;fn();}};return b;
 }
 StackPanel Buttons(params Border[] bs){var p=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,10,0,0)};foreach(var b in bs){b.Margin=new Thickness(0,0,6,0);p.Children.Add(b);}return p;}
 void Add(UIElement el){content.Children.Add(el);}
 void Line(){Add(new Border{Height=1,Background=ColorOf(border),Margin=Pad(0,10)});}
 void Row(string title,string val,string color=null){var r=new DockPanel{Margin=Pad(0,3)};var a=Text(title,12,sub);r.Children.Add(a);var b=Text(val,12.5,color??fg,true);b.HorizontalAlignment=HorizontalAlignment.Right;r.Children.Add(b);Add(r);}
 void Note(string s){var t=Text(s,11.5,sub);t.TextWrapping=TextWrapping.Wrap;t.Margin=new Thickness(0,5,0,0);t.LineHeight=18;Add(t);}
 void Palette(){
  dark=pref.Theme=="深色" || (pref.Theme!="浅色" && Convert.ToInt32(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1)??1)==0);
  fg=dark?"#F4F5F6":"#1B1D20";sub=dark?"#ADB1B9":"#616872";bg=dark?"#202124":"#FFFFFF";border=dark?"#3D4046":"#D9DDE2";soft=dark?"#303237":"#F1F3F5";accent=dark?"#59D6AC":"#04765C";muted=dark?"#FFC477":"#A85C00";
 }
 public Widget(Preferences options,bool image=false,IntPtr owner=default(IntPtr)){
  api=image?new Api():Api.Live();preview=image;pref=options;Title="Nebula · Codex 用量";WindowStyle=WindowStyle.None;AllowsTransparency=true;ResizeMode=ResizeMode.NoResize;ShowInTaskbar=false;ShowActivated=false;Background=Brushes.Transparent;SizeToContent=SizeToContent.Height;WindowStartupLocation=WindowStartupLocation.Manual;UseLayoutRounding=true;
  FontFamily=new FontFamily("Segoe UI,Microsoft YaHei UI");TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
  handle=new WindowInteropHelper(this);Build();
  KeyDown+=(s,e)=>{if(e.Key==Key.Escape){if(settings)Settings(false);else Toggle(false);}};
  if(image)return;
  api.WarmStart();
  SourceInitialized+=(s,e)=>{host=owner==IntPtr.Zero?Host.Find():owner;if(Host.Open(host))handle.Owner=host;else if(owner==IntPtr.Zero){host=IntPtr.Zero;Topmost=true;ShowInTaskbar=true;}else{Dispatcher.BeginInvoke(new Action(Close));return;}Place();};
  SizeChanged+=(s,e)=>Place();
  Loaded+=(s,e)=>{timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(350)};int tick=0;timer.Tick+=(o,a)=>{
   if(host!=IntPtr.Zero&&!Host.Open(host)){Close();return;}
   if(host==IntPtr.Zero && tick%5==0){
    var found=Host.Find();if(found!=IntPtr.Zero){Topmost=false;ShowInTaskbar=false;handle.Owner=found;host=found;}
   }
   Place();if(++tick%5==0)Poll();};timer.Start();Poll();};
 }
 void Build(){
  selector=null;Palette();Width=expanded?350:309;
  var panel=new StackPanel();frame=Box(panel,bg,expanded?17:22,new Thickness(0));frame.BorderBrush=ColorOf(border);frame.BorderThickness=new Thickness(1);Content=frame;
  var top=new Grid{Height=40,Margin=Pad(12,0),Background=Brushes.Transparent,Cursor=Cursors.Hand};
  foreach(int w in new[]{17,32,0,21,32,0,16})top.ColumnDefinitions.Add(new ColumnDefinition{Width=w==0?new GridLength(1,GridUnitType.Star):new GridLength(w)});
  indicator=Text("●",11,accent);balance=Text("—",13,fg,true);cost=Text("—",13,fg,true);arrow=Text(expanded?"⌃":"⌄",16,sub);
  var children=new UIElement[]{indicator,Text("余额",11.5,sub),balance,new Border{Height=14,Width=1,Background=ColorOf(border)},Text("本次",11.5,sub),cost,arrow};
  for(int i=0;i<children.Length;i++){Grid.SetColumn(children[i],i);top.Children.Add(children[i]);}
  top.MouseLeftButtonDown+=(s,e)=>{down=PointToScreen(e.GetPosition(this));dx=pref.X;dy=pref.Y;moving=true;dragged=false;top.CaptureMouse();};
  top.MouseMove+=(s,e)=>{if(!moving)return;var v=PointToScreen(e.GetPosition(this))-down;if(v.Length>4)dragged=true;if(!dragged)return;double scale=VisualTreeHelper.GetDpi(this).DpiScaleX;pref.X=dx-v.X/scale;pref.Y=dy+v.Y/scale;Place();};
  top.MouseLeftButtonUp+=(s,e)=>{if(!moving)return;moving=false;top.ReleaseMouseCapture();if(!dragged)Toggle(!expanded);else pref.Save();};
  top.LostMouseCapture+=(s,e)=>moving=false;
  top.MouseRightButtonUp+=(s,e)=>{if(!expanded)Toggle(true);Settings(true);};
  panel.Children.Add(top);body=new Border{Padding=new Thickness(16,3,16,15),Visibility=expanded?Visibility.Visible:Visibility.Collapsed};panel.Children.Add(body);Render();
 }
 void Toggle(bool show){expanded=show;settings=false;Build();Place();if(show&&!preview)ReadLocal();}
 void Settings(bool show){settings=show;selector=null;body.Child=null;Render();Place();}
 void Place(){
  if(preview||handle.Handle==IntPtr.Zero)return;
  Rect r=SystemParameters.WorkArea;Host.RectI h;
  if(host!=IntPtr.Zero){if(Host.IsIconic(host)||!Host.GetWindowRect(host,out h))return;double scale=Math.Max(1,Host.GetDpiForWindow(host)/96.0);r=new Rect(h.Left/scale,h.Top/scale,(h.Right-h.Left)/scale,(h.Bottom-h.Top)/scale);}
  double x=r.Right-Width-Math.Max(6,pref.X),y=r.Top+Math.Max(7,pref.Y);
  Left=Math.Max(r.Left+7,x);Top=Math.Max(r.Top+7,Math.Min(y,r.Bottom-Math.Max(42,ActualHeight)-10));
 }
 decimal? Amount(out bool estimate){estimate=false;if(api.BalanceNow.HasValue)return api.BalanceNow;
  if(pref.KeyId!=""&&pref.KeyId==api.KeyId&&pref.Used.HasValue&&pref.Initial.HasValue&&api.Used>=pref.Used){estimate=true;return Api.Calibrated(pref.Initial,pref.Used,api.Used);}return null;
 }
 static string Stamp(DateTime t){return t==DateTime.MinValue?"未同步":t.ToString(t.Date==DateTime.Today?"HH:mm:ss":"MM-dd HH:mm");}
 void Render(){
  bool estimate;var value=Amount(out estimate);bool stale=value.HasValue && (api.CachedBalance || (DateTime.Now-(estimate?api.UsageTime:api.AccountTime)).TotalSeconds>(estimate||!api.AccountMode?150:90));
  bool authProblem=api.AccountStatus.Contains("令牌") || api.AccountStatus.Contains("验证未通过") || api.AccountStatus.Contains("授权");
  bool pending=!api.AccountMode && api.UsageTime==DateTime.MinValue;
  balance.Text=value.HasValue?((stale?"旧":"")+(estimate?"≈":"")+"¥"+value.Value.ToString("0.00")):authProblem?"检查授权":api.AccountMode||pending?(busy?"同步中":"待同步"):"待设置";
  balance.Foreground=ColorOf(!value.HasValue||value<pref.Warning||stale?muted:fg);cost.Text=localError==""?total.Cost:"—";
  var notice=api.BillNotice;
  string status=api.Status;
  indicator.Foreground=ColorOf(api.Ok&&localError==""&&!stale?accent:muted);
  if(!settings && !expanded)frame.ToolTip=(active==null?"未选择会话":active.Name)+"\n"+status+" · 点击展开或收起，拖动调整位置";
  else frame.ToolTip=null;
  if(!expanded)return;
  if(settings && body.Child!=null && body.Child==content && selector==null && content!=null && content.Tag as string=="settings")return;
  if(selector!=null && (selector.IsDropDownOpen || selector.IsMouseOver))return;
  content=new StackPanel();body.Child=content;selector=null;
  if(settings){content.Tag="settings";Edit();return;}
  var title=new DockPanel{Margin=Pad(0,6)};title.Children.Add(Text("Nebula",17,fg,true));var state=Text(busy?"同步中…":api.Ok?"已连接":status.Split('，')[0],11.5,api.Ok?accent:muted);state.HorizontalAlignment=HorizontalAlignment.Right;title.Children.Add(state);Add(title);
  if(!value.HasValue){var bar=new DockPanel();var button=ActionButton(authProblem?"重新授权":"设置余额",()=>Settings(true));DockPanel.SetDock(button,Dock.Right);bar.Children.Add(button);bar.Children.Add(Text(authProblem?(api.AccountStatus.Contains("令牌无效")?"系统访问令牌无效":"请检查系统访问令牌"):api.AccountMode||pending?"等待余额同步":"当前 Key 未提供账户余额",12,sub));Add(bar);}
  else Row(estimate?"余额估算 · 仅扣此 Key":"账户余额",Stamp(estimate?api.UsageTime:api.AccountTime),stale?muted:sub);
  if(api.Today.HasValue && api.LogTime.Date==DateTime.Today)Row(api.CachedLog?"今日扣费 · 缓存记录":"今日扣费 · 此 Key 已返回记录","¥"+api.Today.Value.ToString("0.0000"));
  if(api.Allowance.HasValue)Row("令牌剩余 · 非账户余额","¥"+api.Allowance.Value.ToString("0.00"));
  Line();Add(Text(pref.Thread==""?"跟随最近活动 · 并非前台标签":"固定会话",11.5,sub,true));
  var list=new List<ThreadFile>{new ThreadFile{Id="",Name="跟随最近活动"}};list.AddRange(threads);
  selector=new ComboBox{Margin=Pad(0,6),Height=30,FontSize=12,ItemsSource=list,MaxDropDownHeight=255,Padding=Pad(6,3)};
  StyleDrop(selector);selector.SelectedItem=list.FirstOrDefault(x=>x.Id==pref.Thread);
  selector.SelectionChanged+=(s,e)=>{var choice=((ComboBox)s).SelectedItem as ThreadFile;if(choice==null||choice.Id==pref.Thread)return;pref.Thread=choice.Id;pref.Save();selector=null;active=null;total=new Totals();localError="正在切换会话";Dispatcher.BeginInvoke(new Action(()=>{ReadLocal();Render();}));};Add(selector);
  if(localError!="")Note(localError);else{
   if(pref.Thread==""&&active!=null)Add(Text(active.Name,11.5,sub));
   Row("当前模型",meter.Model==""?"—":meter.Model);Row("输入 / 输出",total.Input.ToString("N0")+" / "+total.Output.ToString("N0"));
   Row("缓存命中率",total.Input==0?"—":((double)total.Cached/total.Input).ToString("0.0%"));
   Row("账单匹配  "+total.Matched+" / "+total.Count,"¥"+total.Spent.ToString("0.0000"),accent);
   if(total.Estimated>0)Note(total.Estimated+" 笔待核对，已按 CODEX 参考价估算 ¥"+total.Extra.ToString("0.0000")+"。");
   if(total.Missing>0)Note(total.Missing+" 笔无可用价格，暂未计入。");
  }
  Note((api.CachedLog?"账单缓存  ":"账单更新  ")+Stamp(api.LogTime)+"   ·   用量  "+(api.AccountMode?"按需查询":Stamp(api.UsageTime)));
  if(api.Log.Cooling)Note((status==notice && !busy?"":notice+"。")+"到期自动重试，期间继续本地估算。");
  else if(notice!="")Note(notice);
  if(!api.AccountMode && api.Usage.Error!="")Note("用量："+api.Usage.Error);
  if(api.AccountMode && api.AccountStatus!="")Note(api.AccountStatus+(authProblem?"。请在设置中重新验证。":""));
  if(api.CacheError!="")Note(api.CacheError);
  if(State.Warning!="")Note(State.Warning);
  if(!api.Ok && api.KeyId=="")Note(api.Status);
  Add(Buttons(ActionButton("刷新",()=>Sync(true),true),ActionButton("控制台",ConsolePage),ActionButton("设置",()=>Settings(true)),ActionButton("退出",Close)));
 }
 static void ConsolePage(){try{Process.Start(new ProcessStartInfo("https://apinebula.cc/zh/console"){UseShellExecute=true});}catch{MessageBox.Show("请打开 Nebula 控制台。");}}
 void StyleDrop(ComboBox combo){
  combo.Background=ColorOf(soft);combo.Foreground=ColorOf(fg);combo.BorderBrush=ColorOf(border);
  var itemStyle=new Style(typeof(ComboBoxItem));itemStyle.Setters.Add(new Setter(Control.ForegroundProperty,ColorOf(fg)));
  itemStyle.Setters.Add(new Setter(Control.PaddingProperty,Pad(8,5)));
  var hi=new Trigger{Property=ComboBoxItem.IsHighlightedProperty,Value=true};hi.Setters.Add(new Setter(Control.ForegroundProperty,Brushes.Black));itemStyle.Triggers.Add(hi);
  combo.ItemContainerStyle=itemStyle;
  const string xaml=@"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ComboBox'>
   <Grid>
    <ToggleButton Focusable='False' IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'>
     <ToggleButton.Template><ControlTemplate TargetType='ToggleButton'><Border Background='{TemplateBinding Background}' CornerRadius='7' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1'/></ControlTemplate></ToggleButton.Template>
    </ToggleButton>
    <TextBlock Margin='10,0,26,0' Text='{Binding SelectionBoxItem, RelativeSource={RelativeSource TemplatedParent}}' Foreground='{TemplateBinding Foreground}' VerticalAlignment='Center' TextTrimming='CharacterEllipsis' IsHitTestVisible='False'/>
    <Path Data='M 0 0 L 4 4 L 8 0' Stroke='{TemplateBinding Foreground}' StrokeThickness='1.2' HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,10,0' IsHitTestVisible='False'/>
    <Popup Name='PART_Popup' Placement='Bottom' IsOpen='{TemplateBinding IsDropDownOpen}' AllowsTransparency='True'>
     <Border MinWidth='{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='7' Padding='3'>
      <ScrollViewer MaxHeight='250' VerticalScrollBarVisibility='Auto'><ItemsPresenter/></ScrollViewer>
     </Border>
    </Popup>
   </Grid></ControlTemplate>";
  combo.Template=(ControlTemplate)System.Windows.Markup.XamlReader.Parse(xaml);
 }
 void Edit(){
  var heading=new DockPanel();
  var follow=new CheckBox{Content="随 Codex 启动",Foreground=ColorOf(fg),FontSize=12,IsChecked=!preview && CodexLink.Enabled,VerticalAlignment=VerticalAlignment.Center,ToolTip="登录 Windows 后后台监听 Codex 窗口，关闭 Codex 后停止查账。取消勾选可移除启动项。"};
  follow.Click+=(s,e)=>{
   if(preview)return;
   try{CodexLink.Set(follow.IsChecked==true);}
   catch(Exception ex){follow.IsChecked=CodexLink.Enabled;MessageBox.Show("无法更新联动设置："+ex.Message);}
  };
  DockPanel.SetDock(follow,Dock.Right);heading.Children.Add(follow);heading.Children.Add(Text("余额与显示",16,fg,true));Add(heading);
  Note("方式一  ·  在控制台查看余额，填入后按此 Key 的累计用量推算。充值或使用其他 Key 后请重新校准。");
  var amount=new TextBox{Background=ColorOf(soft),Foreground=ColorOf(fg),BorderBrush=ColorOf(border),CaretBrush=ColorOf(fg),Height=29,Padding=Pad(6,4),Margin=Pad(0,4),MaxLength=14,ToolTip="输入当前人民币余额，例如 100.00"};Add(amount);
  var msg=Text("",11.5,muted);msg.TextWrapping=TextWrapping.Wrap;
  Add(Buttons(ActionButton("前往控制台",ConsolePage),ActionButton("校准余额",()=>{
   decimal x;if(!decimal.TryParse(amount.Text,out x)||x<0){msg.Text="请输入有效金额。";return;}
   if(api.AccountMode){msg.Text="当前使用账户授权。要改用校准，请先清除余额设置。";return;}
   if(api.CachedBalance || !api.Used.HasValue || (DateTime.Now-api.UsageTime).TotalSeconds>45){
    if(!api.Usage.Due(DateTime.UtcNow,true)){msg.Text="用量："+api.Usage.Error;return;}
    msg.Text="请在用量更新后重新点击校准。";Sync(true);return;
   }
   pref.Initial=x;pref.Used=api.Used;pref.KeyId=api.KeyId;pref.Save();Settings(false);
  },true)));
  Line();Add(Text("方式二  ·  账户授权（可选）",12.5,fg,true));
  Note("在星云「个人设置 → 安全设置」复制系统访问令牌，不是 sk- 密钥。由 Windows 加密保存，仅用于向 apinebula.cc 查询账户。");
  if(api.AccountStatus!="")Note(api.AccountStatus);
  var token=new PasswordBox{Background=ColorOf(soft),Foreground=ColorOf(fg),BorderBrush=ColorOf(border),CaretBrush=ColorOf(fg),Height=29,Padding=Pad(6,4),Margin=Pad(0,4),MaxLength=2048};Add(token);
  Add(Buttons(ActionButton("验证并保存",async ()=>{
   if(busy){msg.Text="正在同步，稍后再试。";return;}
   string key=token.Password;
   if(!Api.ValidToken(key)){msg.Text="格式错误。请重新复制完整系统访问令牌，不含空格、换行或说明文字。";return;}
   busy=true;msg.Text="正在验证账户，验证成功后才会保存…";token.IsEnabled=false;
   try{
    var model=api.Copy();var reason=await Task.Run(()=>model.Sync(false,key));api=model;
    if(reason!=""){msg.Text=reason+"。未更改已存授权。";return;}
    token.Clear();if(settings && msg.Parent==content)Settings(false);
   }finally{busy=false;token.IsEnabled=true;Render();}
  }),ActionButton("清除余额设置",()=>{
   if(busy){msg.Text="正在同步，稍后再试。";return;}
   try{Api.Clear();pref.Initial=pref.Used=null;pref.KeyId="";pref.Save();api.BalanceNow=null;token.Clear();Settings(false);Sync(true);}catch{msg.Text="无法清除，请检查本地权限。";}
  })));Add(msg);Line();
  var r=new DockPanel();r.Children.Add(Text("低余额提示  ¥ ",12,sub));var warning=new TextBox{Background=ColorOf(soft),Foreground=ColorOf(fg),BorderBrush=ColorOf(border),CaretBrush=ColorOf(fg),Width=58,Text=pref.Warning.ToString(),Padding=Pad(5,3),MaxLength=9};r.Children.Add(warning);
  var theme=new ComboBox{ItemsSource=new[]{"系统","深色","浅色"},SelectedItem=pref.Theme,Width=88,HorizontalAlignment=HorizontalAlignment.Right};StyleDrop(theme);r.Children.Add(theme);Add(r);
  Add(Buttons(ActionButton("完成",()=>{decimal x;if(!decimal.TryParse(warning.Text,out x)||x<0){msg.Text="请输入有效的提醒金额。";return;}pref.Warning=x;pref.Theme=theme.SelectedItem as string??"系统";pref.Save();settings=false;Build();},true),ActionButton("重置位置",()=>{pref.X=170;pref.Y=53;pref.Save();Place();}),ActionButton("返回",()=>Settings(false))));
 }
 void Poll(){
  if(!settings && pref.Theme=="系统"){bool was=dark;Palette();if(was!=dark)Build();}
  ReadLocal();if(DateTime.Now>=next && (api.KeyId=="" || api.Due()))Sync(false);
 }
 async void ReadLocal(){
  if(reading)return;reading=true;string pinned=pref.Thread;
  try{
   if(DateTime.Now>=nextList){threads=await Task.Run(()=>ThreadFile.List());nextList=DateTime.Now.AddSeconds(pinned==""?4:15);}
   var file=ThreadFile.Select(threads,pinned);if(file==null){localError="未找到会话，请手动选择";active=null;total=new Totals();return;}
   var m=active==null||active.Id!=file.Id?new Meter():meter;
   var bills=api.Bills;
   var t=await Task.Run(()=>{m.Read(file.PathName);return m.Sum(bills);});
   if(pref.Thread!=pinned)return;active=file;meter=m;total=t;localError="";
   // Re-submit on each local read: a background Sync may just have replaced api.
   if(m.Calls.Count>0)api.Observe(m.Calls[m.Calls.Count-1].At);
  }catch{localError="会话读取失败，请检查选择";}finally{reading=false;Render();}
 }
 async void Sync(bool force){
  if(busy)return;busy=true;Render();
  try{var nextApi=api.Copy();await Task.Run(()=>nextApi.Sync(force));api=nextApi;}
  finally{busy=false;next=DateTime.Now.AddSeconds(api.KeyId==""?30:1);ReadLocal();Render();}
 }
 public void Snapshot(string folder){
  api.Ok=true;api.Status="已连接";api.LogTime=api.UsageTime=DateTime.Now;api.Today=1.246m;api.Used=2m;api.KeyId="sample";
  meter.Model="gpt-6.3-astra";total=new Totals{Input=163820,Output=7629,Cached=120000,Matched=11,Spent=.3026m,Estimated=1,Extra=.0083m};
  pref.Thread="example";threads.Add(new ThreadFile{Id="example",Name="示例对话  ·  账单核对"});
  foreach(string name in new[]{"capsule","detail","settings","dark","cooldown"}){
   if(name=="cooldown"){
    api.Log.Fail(new HttpFailure(429,"1200"),DateTime.UtcNow);api.CachedLog=true;
    api.Status=api.BillNotice;api.Ok=false;
   }
   expanded=name!="capsule";settings=name=="settings";pref.Theme=(name=="dark"||name=="cooldown")?"深色":"浅色";
   if(name=="dark"||name=="cooldown"||name=="capsule"){api.BalanceNow=85.28m;api.AccountTime=DateTime.Now;}else api.BalanceNow=null;
   Build();frame.Measure(new Size(Width,double.PositiveInfinity));var size=new Size(Width,Math.Ceiling(frame.DesiredSize.Height));frame.Arrange(new Rect(size));frame.UpdateLayout();
   var img=new RenderTargetBitmap((int)size.Width*2,(int)size.Height*2,192,192,PixelFormats.Pbgra32);img.Render(frame);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(img));using(var f=File.Create(Path.Combine(folder,name+".png")))enc.Save(f);
  }
 }
 [STAThread]public static int Main(string[] args){
  if(args.Length==1){
   try{
    if(args[0]=="--watch")return CodexLink.Watch();
    if(args[0]=="--follow-activity"){
     State.Prepare();
     if(File.Exists(Preferences.FileName)){
      var json=new JavaScriptSerializer();
      var options=json.Deserialize<Dictionary<string,object>>(File.ReadAllText(Preferences.FileName));
      options["Thread"]="";
      string temp=Preferences.FileName+"."+Guid.NewGuid()+".tmp";
      try{File.WriteAllText(temp,json.Serialize(options));File.Replace(temp,Preferences.FileName,null);}
      finally{if(File.Exists(temp))File.Delete(temp);}
     }
     return 0;
    }
    if(args[0]=="--enable-link"||args[0]=="--disable-link"){CodexLink.Set(args[0]=="--enable-link");return 0;}
   }catch{return 1;}
  }
  bool linked=args.Length==1 && args[0]=="--attached";
  var owner=linked?Host.Find():IntPtr.Zero;
  if(linked && (!CodexLink.Enabled || owner==IntPtr.Zero))return 0;
  var app=new Application();
  if(args.Length==2 && args[0]=="--preview"){var sample=new Widget(new Preferences(),true);sample.Snapshot(args[1]);return 0;}
  bool created;using(var m=new Mutex(true,CodexLink.WidgetMutex,out created)){
   if(!created)return 0;
   State.Prepare();
   var prefs=Preferences.Read();
   app.Run(new Widget(prefs,false,owner));return 0;
  }
 }
}
