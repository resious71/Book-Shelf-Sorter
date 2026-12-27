# 도움말 화면 사진을 찍는 도구. 앱을 화면 자동화(UI Automation)로 움직이고, 설명할 곳에 번호를 그려 저장한다.
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing
[Console]::OutputEncoding=[Text.Encoding]::UTF8
Add-Type -ReferencedAssemblies System.Drawing @'
using System;using System.Collections.Generic;using System.Drawing;using System.Drawing.Drawing2D;using System.Drawing.Imaging;using System.Runtime.InteropServices;using System.Text;
public static class Shots{
 delegate bool E(IntPtr h,IntPtr l);
 [DllImport("user32.dll")] static extern bool EnumWindows(E e,IntPtr l);
 [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int p);
 [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
 [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h,IntPtr dc,uint f);
 [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out R r);
 [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr a,int x,int y,int w,int t,uint f);
 [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h,uint m,IntPtr w,IntPtr l);
 [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
 struct R{public int a,b,c,d;}
 public static void Resize(IntPtr h,double w,double t){R r;GetWindowRect(h,out r);SetWindowPos(h,IntPtr.Zero,60,40,(int)w,(int)t,0x14);}
 public static double Width(IntPtr h){R r;GetWindowRect(h,out r);return r.c-r.a;}
 public static List<IntPtr> Windows(int pid){var o=new List<IntPtr>();EnumWindows((h,l)=>{int p;GetWindowThreadProcessId(h,out p);R r;if(p==pid&&IsWindowVisible(h)&&GetWindowRect(h,out r)&&r.c-r.a>40&&r.d-r.b>30)o.Add(h);return true;},IntPtr.Zero);return o;}
 // 앱이 그린 부분만 남긴다. 모니터 배율이 다르면 창보다 작게 그려진다.
 static Bitmap Grab(IntPtr h,out R r,out double k){GetWindowRect(h,out r);int w=r.c-r.a,t=r.d-r.b;var b=new Bitmap(w,t,PixelFormat.Format32bppArgb);using(var g=Graphics.FromImage(b)){var dc=g.GetHdc();PrintWindow(h,dc,2);g.ReleaseHdc(dc);}
  int x=w-1;while(x>10&&b.GetPixel(x,Math.Min(t-1,60)).A==0)x--;int y=t-1;while(y>10&&b.GetPixel(Math.Min(20,w-1),y).A==0)y--;k=(x+1.0)/w;
  var o=new Bitmap(x+1,y+1,PixelFormat.Format32bppArgb);using(var g=Graphics.FromImage(o)){g.Clear(Color.FromArgb(246,248,252));g.DrawImage(b,new Rectangle(0,0,x+1,y+1),new Rectangle(0,0,x+1,y+1),GraphicsUnit.Pixel);}b.Dispose();return o;}
 public static string Save(IntPtr h,string path,double[] marks,double[] crop,double margin,IntPtr[] popups){
  R r;double k;var b=Grab(h,out r,out k);
  using(var g=Graphics.FromImage(b)){g.SmoothingMode=SmoothingMode.AntiAlias;g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
   foreach(var q in popups){R s;double z;var o=Grab(q,out s,out z);o.MakeTransparent(Color.Black);g.DrawImage(o,(float)((s.a-r.a)*k),(float)((s.b-r.b)*k),o.Width,o.Height);o.Dispose();}
   var orange=Color.FromArgb(224,82,22);
   using(var pen=new Pen(orange,3))using(var fill=new SolidBrush(orange))using(var ring=new Pen(Color.White,2))using(var font=new Font("Segoe UI",17,FontStyle.Bold,GraphicsUnit.Pixel))using(var f=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center}){
    for(int i=0;i+3<marks.Length;i+=4){float x=(float)((marks[i]-r.a)*k)-4,y=(float)((marks[i+1]-r.b)*k)-4,w=(float)(marks[i+2]*k)+8,t=(float)(marks[i+3]*k)+8;
     using(var p=new GraphicsPath()){float d=14;p.AddArc(x,y,d,d,180,90);p.AddArc(x+w-d,y,d,d,270,90);p.AddArc(x+w-d,y+t-d,d,d,0,90);p.AddArc(x,y+t-d,d,d,90,90);p.CloseFigure();g.DrawPath(pen,p);}}
    for(int i=0;i+3<marks.Length;i+=4){float x=(float)((marks[i]-r.a)*k)-4,y=(float)((marks[i+1]-r.b)*k)-4;x=Math.Max(16,Math.Min(b.Width-16,x));y=Math.Max(16,Math.Min(b.Height-16,y));
     var c=new RectangleF(x-14,y-14,28,28);g.FillEllipse(fill,c);g.DrawEllipse(ring,c);c.Y+=1;g.DrawString((i/4+1).ToString(),font,Brushes.White,c,f);}}}
  var area=new Rectangle(0,0,b.Width,b.Height);
  if(crop!=null&&crop.Length==4){var c=Rectangle.FromLTRB((int)((crop[0]-r.a)*k-margin),(int)((crop[1]-r.b)*k-margin),(int)((crop[0]+crop[2]-r.a)*k+margin),(int)((crop[1]+crop[3]-r.b)*k+margin));area.Intersect(c);}
  using(var o=b.Clone(area,PixelFormat.Format24bppRgb)){o.SetResolution(144,144);o.Save(path,ImageFormat.Png);}b.Dispose();return System.IO.Path.GetFileName(path)+" "+area.Width+"x"+area.Height;}
 [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr p,E e,IntPtr l);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,StringBuilder s,int n);
 [DllImport("user32.dll")] static extern int GetDlgCtrlID(IntPtr h);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h,uint m,IntPtr w,string l);
 static string C(IntPtr h){var s=new StringBuilder(200);GetClassName(h,s,200);return s.ToString();}
 // 파일을 고르는 Windows 창에 경로를 넣고 확인을 누른다.
 public static void Dialog(int pid,string path){for(int n=0;n<20;n++){System.Threading.Thread.Sleep(400);IntPtr d=IntPtr.Zero,e=IntPtr.Zero;foreach(var h in Windows(pid))if(C(h)=="#32770")d=h;if(d==IntPtr.Zero)continue;
  EnumChildWindows(d,(h,l)=>{int i=GetDlgCtrlID(h);if(C(h)=="Edit"&&IsWindowVisible(h)&&(i==1001||i==1148))e=h;return true;},IntPtr.Zero);if(e==IntPtr.Zero)continue;
  SendMessage(e,0xC,IntPtr.Zero,path);System.Threading.Thread.Sleep(300);PostMessage(d,0x111,(IntPtr)1,IntPtr.Zero);return;}throw new Exception("파일 창이 없습니다");}
 public static void Click(IntPtr h,double sx,double sy){R r;GetWindowRect(h,out r);var l=(IntPtr)(((int)(sy-r.b)<<16)|((int)(sx-r.a)&0xffff));PostMessage(h,0x200,IntPtr.Zero,l);System.Threading.Thread.Sleep(150);PostMessage(h,0x201,(IntPtr)1,l);System.Threading.Thread.Sleep(60);PostMessage(h,0x202,IntPtr.Zero,l);}
}
'@
[void][Shots]::SetProcessDPIAware()
$A=[Windows.Automation.AutomationElement];$CT=[Windows.Automation.ControlType];$ValueP=[Windows.Automation.ValuePattern];$InvokeP=[Windows.Automation.InvokePattern]
function Cond($prop,$v){New-Object Windows.Automation.PropertyCondition($A::"${prop}Property",$v)}
function In($r,$type,$n){$r.FindFirst('Descendants',(New-Object Windows.Automation.AndCondition((Cond ControlType $CT::$type),(Cond Name $n))))}
function Id($r,$id){$r.FindFirst('Descendants',(Cond AutomationId $id))}
function Start-App($exe,$data){
 $script:p=Start-Process $exe "--data-dir `"$data`"" -PassThru
 while(-not $p.MainWindowHandle -or $p.MainWindowHandle -eq 0){Start-Sleep -Milliseconds 50;$p.Refresh();if($p.HasExited){throw "앱이 바로 끝났습니다. $($p.ExitCode)"}}
 $script:h=$p.MainWindowHandle;$script:root=$A::FromHandle($h);Start-Sleep -Milliseconds 1200
 $k=[Shots]::Width($h)/1360;[Shots]::Resize($h,1180*$k,740*$k);Start-Sleep -Milliseconds 400;
 # 배율이 다른 모니터로 옮겨질 수 있어 한 번 더 맞춘다. 150% 배율 기준
 [Shots]::Resize($h,1770,1110);Start-Sleep -Milliseconds 700}
function Stop-App{$p.CloseMainWindow()|Out-Null;if(-not $p.WaitForExit(5000)){$p.Kill()}}
function Win($n,$sec=8){$t=[Diagnostics.Stopwatch]::StartNew();do{$w=$A::RootElement.FindFirst('Descendants',(New-Object Windows.Automation.AndCondition((Cond Name $n),(Cond ProcessId $p.Id),(Cond ControlType $CT::Window))));if($w){Start-Sleep -Milliseconds 700;return $w};Start-Sleep -Milliseconds 150}while($t.Elapsed.TotalSeconds -lt $sec);throw "창이 없습니다: $n"}
function Press($r,$n){$b=In $r Button $n;if(-not $b){throw "단추가 없습니다: $n"};if(-not $b.Current.IsEnabled){throw "단추를 누를 수 없습니다: $n"};$b.GetCurrentPattern($InvokeP::Pattern).Invoke();Start-Sleep -Milliseconds 700}
# 창을 여는 단추는 창이 닫힐 때까지 돌아오지 않으므로 따로 누른다.
function Open($r,$n){$b=In $r Button $n;if(-not $b){throw "단추가 없습니다: $n"};$b.SetFocus();$ps=[PowerShell]::Create();[void]$ps.AddScript({param($b)$b.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()}).AddArgument($b);[void]$ps.BeginInvoke();Start-Sleep -Milliseconds 600}
Add-Type -Namespace Shots -Name Keys -MemberDefinition '[DllImport("user32.dll")] public static extern void keybd_event(byte k,byte s,uint f,UIntPtr e);'
# Ctrl을 누른 채 단추를 누른다. 책장에서 여러 권을 고를 때 쓴다.
function CtrlPress($r,$n){[Shots.Keys]::keybd_event(0x11,0,0,[UIntPtr]::Zero);try{Start-Sleep -Milliseconds 100;Press $r $n}finally{[Shots.Keys]::keybd_event(0x11,0,2,[UIntPtr]::Zero)}}
function PickMore($e){$e.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).AddToSelection();Start-Sleep -Milliseconds 400}
function Pick($e){if(-not $e){throw '고를 항목이 없습니다'};$e.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select();Start-Sleep -Milliseconds 600}
function Tab($r,$n){Pick (In $r TabItem $n)}
function Chip($list,$n){Pick (In (In $root List $list) ListItem $n)}
# 화면 밖에 있는 행도 찾는다.
function Find-In($list,$n){if(-not $list){throw "목록이 없습니다: $n"};$x=$list.GetCurrentPattern([Windows.Automation.ItemContainerPattern]::Pattern).FindItemByProperty($null,$A::NameProperty,$n);if(-not $x){throw "항목이 없습니다: $n"}
 $o=$null;if($x.TryGetCurrentPattern([Windows.Automation.VirtualizedItemPattern]::Pattern,[ref]$o)){$o.Realize();Start-Sleep -Milliseconds 200};$x}
function Row($n,$grid=(In $root DataGrid '책 목록')){Find-In $grid $n}
function Item($list,$n){Find-In $list $n}
function Type-In($r,$n,$v){(In $r Edit $n).GetCurrentPattern($ValueP::Pattern).SetValue($v);Start-Sleep -Milliseconds 500}
function Combo($r,$n,$v){$c=In $r ComboBox $n;$e=$c.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern);$e.Expand();Start-Sleep -Milliseconds 400;$ok=$false
 for($n=0;$n -lt 10 -and -not $ok;$n++){if($n){if($e.Current.ExpandCollapseState -ne 'Expanded'){$e.Expand()};Start-Sleep -Milliseconds 300}
 foreach($x in $c.FindAll('Descendants',(Cond ControlType $CT::ListItem))){$t=$x.FindFirst('Descendants',(Cond ControlType $CT::Text));if($x.Current.Name -eq $v -or $t -and $t.Current.Name -eq $v){$x.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select();$ok=$true;break}}}
 if(-not $ok){throw "고를 값이 없습니다: $v"};$e.Collapse();Start-Sleep -Milliseconds 300}
function Wait-Status($re,$sec=20){$t=[Diagnostics.Stopwatch]::StartNew();while((Id $root 'StatusText').Current.Name -notmatch $re){if($t.Elapsed.TotalSeconds -gt $sec){throw "기다리던 상태가 아닙니다: $re / $((Id $root 'StatusText').Current.Name)"};Start-Sleep -Milliseconds 150};Start-Sleep -Milliseconds 900}
function Rect($e){if($e -is [array]){$r=$null;foreach($x in $e){if(-not $x){throw '표시할 곳이 없습니다'};$q=$x.Current.BoundingRectangle;if($r){$r.Union($q)}else{$r=$q}};$r}else{if(-not $e){throw '표시할 곳이 없습니다'};$r=$e.Current.BoundingRectangle
  # 표의 행은 보이는 부분보다 길 수 있어 표 안쪽만 표시한다.
  if($e.Current.ControlType -eq $CT::DataItem){$g=[Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($e);$r.Intersect($g.Current.BoundingRectangle)};$r}}
function Flat($r){[double]$r.X,[double]$r.Y,[double]$r.Width,[double]$r.Height}
# $marks: 번호를 붙일 요소들(배열 하나가 번호 하나). $crop: 이 요소들을 감싸는 부분만 저장.
function Snap($name,$w=$root,$marks=@(),$crop=$null,$margin=18,[switch]$popup){
 $m=@();foreach($x in $marks){$m+=Flat (Rect $x)};$c=$null;if($crop){$c=[double[]](Flat (Rect $crop))}
 $hw=[IntPtr]$w.Current.NativeWindowHandle;$pop=@();if($popup){$pop=@([Shots]::Windows($p.Id)|?{$_ -ne $hw -and $_ -ne $h})}
 [Shots]::Save($hw,(Join-Path $Out "$name.png"),[double[]]$m,$c,$margin,[IntPtr[]]$pop)}
