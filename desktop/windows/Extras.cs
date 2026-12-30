using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
partial class Studio {
 CheckBox useGpu=new CheckBox{Text="抠图换底 GPU 加速 · 可回退 CPU",Left=13,Top=9,Width=262,Height=32,Checked=false};
 ComboBox sizes=new ComboBox{Left=14,Top=292,Width=250,DropDownStyle=ComboBoxStyle.DropDownList};
 ComboBox backs=new ComboBox{Left=14,Top=238,Width=250,DropDownStyle=ComboBoxStyle.DropDownList};
 TrackBar power=new TrackBar{Left=8,Top=82,Width=260,Minimum=10,Maximum=100,Value=65,TickStyle=TickStyle.None};
 Button stopEngine;Process running;bool stopped;
 void SetupExtras(){
  tabs.ItemSize=new Size(69,36);tabs.TabPages[0].Text="修图";tabs.TabPages[1].Text="创作";
  var tools=new TabPage("人像"){BackColor=side,AutoScroll=true};var library=new TabPage("作品"){BackColor=side,AutoScroll=true};tabs.TabPages.Add(tools);tabs.TabPages.Add(library);
  tools.Controls.Add(useGpu);var caption=Txt(tools,"高清修复强度   65%",14,45,249,30);power.ValueChanged+=(s,e)=>caption.Text="高清修复强度   "+power.Value+"%";tools.Controls.Add(power);
  Btn(tools,"AI 高清修复 · 最大正脸",14,121,250,()=>ProcessImage("restore"),true);
  Btn(tools,"智能抠图 · 透明 PNG",14,169,250,()=>ProcessImage("cut"));
  Txt(tools,"换底 / 证件照",14,209,250,26);backs.Items.AddRange(new string[]{"白底","蓝底","红底","浅灰底","从图片选择背景…"});backs.SelectedIndex=0;tools.Controls.Add(backs);
  sizes.Items.AddRange(new string[]{"原始尺寸","一寸   295 × 413","二寸   413 × 579","小二寸   413 × 531","方形   600 × 600"});sizes.SelectedIndex=0;tools.Controls.Add(sizes);
  Btn(tools,"制作换底照片",14,341,250,()=>ProcessImage(backs.SelectedIndex==4?"photo":"solid"),true);
  stopEngine=Btn(tools,"取消处理",14,390,250,()=>{if(running!=null&&!running.HasExited){stopped=true;running.Kill();}});stopEngine.Enabled=false;
  Txt(tools,"本地处理，不上传。修复可能改变五官。\n结果作为新画布打开，请先保存原作品。\n证件照请核对头部位置和受理规格。",14,437,250,101);
  SetupLibrary(library);SetupUpdates(library);
 }
 static string EnginePath(){return Path.Combine(home,"engine","NewPhotoEngine.exe");}
 async void ProcessImage(string mode){
  if(busy||!CanChange())return;string dir=Path.Combine(Path.GetTempPath(),"NewPhoto-"+Guid.NewGuid().ToString("N"));string bg=null;
  if(mode=="photo")using(var pick=new OpenFileDialog{Filter="背景图片|*.jpg;*.jpeg;*.png;*.bmp"}){if(pick.ShowDialog()!=DialogResult.OK)return;bg=pick.FileName;}
  try{
   if(!File.Exists(EnginePath()))throw new Exception("请安装含离线引擎的完整版本。");
   SelectMode(false);Directory.CreateDirectory(dir);var i=sizes.SelectedIndex;var c=new[]{Color.White,Color.FromArgb(67,142,219),Color.FromArgb(220,32,42),Color.Gainsboro,Color.White}[backs.SelectedIndex];
   var cfg=new{mode=mode,gpu=useGpu.Checked && mode!="restore",strength=power.Value,width=new[]{0,295,413,413,600}[i],height=new[]{0,413,579,531,600}[i],color=new[]{c.R,c.G,c.B}};
   File.WriteAllText(Path.Combine(dir,"job.json"),new JavaScriptSerializer().Serialize(cfg));
   if(bg!=null)using(var background=Decode(bg))background.Save(Path.Combine(dir,"background.png"),ImageFormat.Png);
   using(var input=Render(int.MaxValue))input.Save(Path.Combine(dir,"input.png"),ImageFormat.Png);
   stopped=false;busy=true;UpdateMode();stopEngine.Enabled=true;status.Text="正在本机处理，请稍候…";
   running=Process.Start(new ProcessStartInfo(EnginePath()){WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true});bool ended=await Task.Run(()=>running.WaitForExit(cfg.gpu?45000:120000));
   if(!ended && !running.HasExited){running.Kill();running.WaitForExit();}
   if(!stopped && cfg.gpu && (!ended || running.ExitCode!=0)){
    running.Dispose();running=null;status.Text="GPU 不可用，正在使用 CPU 重试…";
    var serializer=new JavaScriptSerializer();var fallback=serializer.Deserialize<System.Collections.Generic.Dictionary<string,object>>(serializer.Serialize(cfg));fallback["gpu"]=false;
    File.WriteAllText(Path.Combine(dir,"job.json"),serializer.Serialize(fallback));
    running=Process.Start(new ProcessStartInfo(EnginePath()){WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true});
    if(!await Task.Run(()=>running.WaitForExit(120000))&&!running.HasExited){running.Kill();running.WaitForExit();}
   }
   if(stopped){status.Text="已取消处理";return;}
   if(running.ExitCode!=0){var error=Path.Combine(dir,"error.txt");throw new Exception(File.Exists(error)?File.ReadAllText(error):"本地处理未完成，请关闭 GPU 后重试。");}
   var output=Decode(Path.Combine(dir,"result.png"));busy=false;UpdateMode();SetPic(output,mode=="restore"?"高清修复":mode=="cut"?"透明抠图":"换底照片");saved=null;dirty=true;ShowSize();ScheduleDraft();
  }catch(Exception ex){status.Text="未修改原图";MessageBox.Show(this,ex.Message,"人像工具");}
  finally{if(running!=null){running.Dispose();running=null;}busy=false;UpdateMode();stopEngine.Enabled=false;try{if(Directory.Exists(dir))Directory.Delete(dir,true);}catch{status.Text="请清理临时目录："+dir;}}
 }
}
