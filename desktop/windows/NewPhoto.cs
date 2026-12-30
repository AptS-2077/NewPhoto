using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.IO;
using System.Net.Http;
using System.Web.Script.Serialization;
using System.Collections.Generic;
partial class Studio:Form {
 Color dark=Color.FromArgb(23,30,44),side=Color.FromArgb(34,44,61),mint=Color.FromArgb(108,231,202);
 PictureBox view=new PictureBox(); Label status=new Label(); TrackBar[] bars=new TrackBar[3]; ComboBox crop=new ComboBox(); Bitmap original,preview; int turn; bool mirror,changing,dirty; string title="示例 · 日落山谷"; Button generate;TextBox prompt,key,model;TabControl tabs;
 Button Btn(Control p,string t,int x,int y,int w,Action click,bool primary=false){var b=new Button{Text=t,Left=x,Top=y,Width=w,Height=38,FlatStyle=FlatStyle.Flat,BackColor=primary?mint:Color.FromArgb(54,68,89),ForeColor=primary?dark:Color.White,Cursor=Cursors.Hand};b.FlatAppearance.BorderSize=0;b.Click+=(s,e)=>Safe(click);p.Controls.Add(b);return b;}
 void Safe(Action a){try{a();}catch(Exception ex){MessageBox.Show(this,ex.Message,"NewPhoto 提示");}}
 Label Txt(Control p,string t,int x,int y,int w,int h){var l=new Label{Text=t,Left=x,Top=y,Width=w,Height=h,TextAlign=ContentAlignment.MiddleLeft};p.Controls.Add(l);return l;}
 TextBox Box(Control p,int y,int h,string text){var b=new TextBox{Left=18,Top=y,Width=254,Height=h,Text=text,Multiline=h>40,BackColor=dark,ForeColor=Color.White,BorderStyle=BorderStyle.FixedSingle};p.Controls.Add(b);return b;}
 public Studio(){Text="NewPhoto   /   影像工作室   3.0";Font=new Font("Microsoft YaHei UI",10);BackColor=dark;ForeColor=Color.White;StartPosition=FormStartPosition.CenterScreen;ClientSize=new Size(1090,706);MinimumSize=new Size(800,550);AutoScaleMode=AutoScaleMode.None;
 var top=new Panel{Dock=DockStyle.Top,Height=72,BackColor=side};var right=new Panel{Dock=DockStyle.Right,Width=306,Padding=new Padding(4),BackColor=side};status.Dock=DockStyle.Bottom;status.Height=44;status.TextAlign=ContentAlignment.MiddleCenter;status.ForeColor=mint;
 view.Dock=DockStyle.Fill;view.SizeMode=PictureBoxSizeMode.Zoom;var frame=new Panel{Dock=DockStyle.Fill,Padding=new Padding(25,25,25,0)};frame.Controls.Add(view);Controls.Add(frame);Controls.Add(status);Controls.Add(right);Controls.Add(top);
 var brand=Txt(top,"NewPhoto",24,0,175,72);brand.Font=new Font(Font.FontFamily,19,FontStyle.Bold);brand.ForeColor=mint;Btn(top,"打开图片",211,17,116,Open);Btn(top,"粘贴图片",339,17,112,Paste);Btn(top,"另存为…",463,17,124,Save,true);Btn(top,"批量导出",599,17,125,Batch);
 tabs=new TabControl{Dock=DockStyle.Fill,ItemSize=new Size(140,36),SizeMode=TabSizeMode.Fixed};right.Controls.Add(tabs);var edit=new TabPage("本地修图"){BackColor=side,AutoScroll=true};var ai=new TabPage("AI 创作"){BackColor=side,AutoScroll=true};tabs.TabPages.Add(edit);tabs.TabPages.Add(ai);
 Txt(edit,"画面方向",18,10,190,32);Btn(edit,"向右旋转 90°",18,47,122,()=>{turn=(turn+(mirror?3:1))%4;RefreshPic();});Btn(edit,"水平翻转",150,47,122,()=>{mirror=!mirror;RefreshPic();});Txt(edit,"裁剪比例",18,95,200,30);crop.SetBounds(18,129,254,32);crop.DropDownStyle=ComboBoxStyle.DropDownList;crop.Items.AddRange(new string[]{"保持原比例","1 : 1    方形","4 : 5    人像","16 : 9   横屏","9 : 16   竖屏"});crop.SelectedIndex=0;edit.Controls.Add(crop);crop.SelectedIndexChanged+=(s,e)=>RefreshPic();
 for(int i=0;i<3;i++){string name=new[]{"亮度","对比度","饱和度"}[i];var l=Txt(edit,name+"    0",18,168+i*64,240,28);var b=bars[i]=new TrackBar{Left=12,Top=194+i*64,AutoSize=false,Height=36,Width=264,Minimum=-100,Maximum=100,TickStyle=TickStyle.None};edit.Controls.Add(b);b.ValueChanged+=(s,e)=>{l.Text=name+"    "+b.Value;RefreshPic();};}
 Btn(edit,"黑白",18,363,77,()=>Tone(0,12,-100));Btn(edit,"鲜明",105,363,78,()=>Tone(4,15,30));Btn(edit,"柔光",193,363,79,()=>Tone(15,-15,-12));FaceTools(edit);SetupBeauty(edit);
 Txt(ai,"描述你希望得到的画面",18,8,255,34);prompt=Box(ai,47,126,"");Txt(ai,"OpenAI 模型名称",18,180,250,32);model=Box(ai,216,30,"gpt-image-1");Txt(ai,"API 密钥 · 仅在本次会话使用",18,258,260,32);key=Box(ai,295,30,"");key.UseSystemPasswordChar=true;generate=Btn(ai,"生成一张图片",18,350,254,Generate,true);Txt(ai,"仅在点击并确认后向 api.openai.com 发送提示词和认证信息，不上传当前照片。需要可用的 API 账户，生成可能收费。\n\n生成结果会替换画布，请先保存作品。",18,400,253,162);
 AllowDrop=true;DragEnter+=(s,e)=>{if(e.Data.GetDataPresent(DataFormats.FileDrop))e.Effect=DragDropEffects.Copy;};DragDrop+=(s,e)=>Safe(()=>LoadPic(((string[])e.Data.GetData(DataFormats.FileDrop))[0]));KeyPreview=true;KeyDown+=(s,e)=>{if(e.Control&&(e.KeyCode==Keys.O||e.KeyCode==Keys.S)){e.SuppressKeyPress=true;if(e.KeyCode==Keys.O)Safe(Open);else Safe(Save);}};FormClosing+=(s,e)=>e.Cancel=!CanChange();original=Demo();SetupTools(frame);SetupZoom(frame);SetupOffline(right);SetupExtras();Reset();NewHistory();}
 bool CanChange(){return busy?false:!dirty||MessageBox.Show(this,"当前作品尚未保存，仍要继续吗？","NewPhoto",MessageBoxButtons.YesNo)==DialogResult.Yes;}
 void Tone(int a,int b,int c){changing=true;bars[0].Value=a;bars[1].Value=b;bars[2].Value=c;changing=false;RefreshPic();}
 void Reset(){faces=null;changing=true;region=new RectangleF(0,0,1,1);turn=0;mirror=false;crop.SelectedIndex=0;Tone(0,0,0);}
 void SetPic(Bitmap b,string name){original.Dispose();original=b;title=name;ResetZoom();Reset();NewHistory();tabs.SelectedIndex=0;}
 void Open(){using(var d=new OpenFileDialog{Filter="图片|*.png;*.jpg;*.jpeg;*.bmp"})if(d.ShowDialog()==DialogResult.OK)LoadPic(d.FileName);}
 void LoadPic(string f){if(!CanChange())return;SetPic(Decode(f),Path.GetFileName(f));}
 static Bitmap Decode(string f){using(var b=Image.FromFile(f)){if((long)b.Width*b.Height>40000000)throw new Exception("请使用不超过 4000 万像素的图片。");if(Array.IndexOf(b.PropertyIdList,274)>=0){int o=b.GetPropertyItem(274).Value[0];if(o==6)b.RotateFlip(RotateFlipType.Rotate90FlipNone);if(o==8)b.RotateFlip(RotateFlipType.Rotate270FlipNone);if(o==3)b.RotateFlip(RotateFlipType.Rotate180FlipNone);}return new Bitmap(b);}}
 void Paste(){if(!Clipboard.ContainsImage())throw new Exception("剪贴板里没有图片。");if(CanChange())using(var b=Clipboard.GetImage()){SetPic(new Bitmap(b),"剪贴板");saved=null;dirty=true;ShowSize();ScheduleDraft();}}
 bool busy;
 readonly CheckBox offline=new CheckBox{Dock=DockStyle.Bottom,Height=43,Checked=true,Padding=new Padding(10,0,0,0)};
 void SetupOffline(Panel panel){
  panel.Controls.Add(offline);offline.CheckedChanged+=(s,e)=>UpdateMode();UpdateMode();
 }
 void UpdateMode(){
  bool local=offline.Checked;
  offline.Enabled=!busy;
  offline.Text=local?"离线模式  ·  仅本地处理":"离线模式已关闭  ·  允许 AI 联网";
  offline.ForeColor=local?mint:Color.Khaki;
  if(local)key.Clear();
  key.Enabled=model.Enabled=generate.Enabled=!local&&!busy;
  generate.Text=local?"离线中 · 取消下方勾选可联网":busy?"生成中，请稍候…":"生成一张图片";
  tabs.TabPages[1].Text=local?"AI 创作（离线）":"AI 创作";
  tabs.TabPages[0].Enabled=!busy;
 }
 void CheckOffline(){
  if(!offline.Checked||generate.Enabled||key.Enabled||!CanChange())throw new Exception("offline default");
  Generate();if(busy)throw new Exception("offline guard");
  offline.Checked=false;if(!generate.Enabled||!key.Enabled)throw new Exception("online toggle");
  key.Text="test-only";busy=true;UpdateMode();if(offline.Enabled||generate.Enabled)throw new Exception("busy");
  busy=false;UpdateMode();offline.Checked=true;if(key.TextLength!=0||!tabs.TabPages[0].Enabled||generate.Enabled)throw new Exception("offline switch");
 }
 async void Generate(){if(offline.Checked||busy)return;if(string.IsNullOrWhiteSpace(key.Text)||string.IsNullOrWhiteSpace(prompt.Text)||string.IsNullOrWhiteSpace(model.Text)){MessageBox.Show("请填写画面描述、模型名称和 API 密钥。");return;}if(!CanChange()||MessageBox.Show("向 OpenAI 发送提示词并生成一张图片？可能产生费用。","确认生成",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;if(offline.Checked)return;SelectMode(false);busy=true;UpdateMode();try{var json=new JavaScriptSerializer{MaxJsonLength=64000000};using(var http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false})){http.Timeout=TimeSpan.FromMinutes(3);http.DefaultRequestHeaders.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",key.Text.Trim());using(var resp=await http.PostAsync("https://api.openai.com/v1/images/generations",new StringContent(json.Serialize(new{model=model.Text.Trim(),prompt=prompt.Text,n=1,size="1024x1024"}),System.Text.Encoding.UTF8,"application/json"))){if(!resp.IsSuccessStatusCode){MessageBox.Show("请求未成功：HTTP "+(int)resp.StatusCode+"。请检查密钥、账户余额和模型权限。");return;}var root=(Dictionary<string,object>)json.DeserializeObject(await resp.Content.ReadAsStringAsync());var data=(Dictionary<string,object>)((object[])root["data"])[0];using(var stream=new MemoryStream(Convert.FromBase64String((string)data["b64_json"])))using(var b=new Bitmap(stream)){SetPic(new Bitmap(b),"AI 生成");saved=null;dirty=true;ShowSize();ScheduleDraft();}}}}catch{MessageBox.Show("未能获取图片，请检查网络及模型是否支持 Base64 图片返回。重试前请核对费用。");}finally{busy=false;UpdateMode();}}
 static Bitmap Demo(){var b=new Bitmap(1600,1100);using(var g=Graphics.FromImage(b)){g.SmoothingMode=SmoothingMode.AntiAlias;using(var sky=new LinearGradientBrush(new Rectangle(0,0,1600,1100),Color.FromArgb(53,75,137),Color.FromArgb(255,178,121),90f))g.FillRectangle(sky,0,0,1600,1100);g.FillEllipse(Brushes.LemonChiffon,980,244,260,260);var r=new Random(17);for(int j=0;j<5;j++){var points=new List<Point>{new Point(0,1100)};double noise=0;for(int x=0;x<=1600;x+=4){noise=noise*.96+r.Next(-6,7);points.Add(new Point(x,(int)(530+j*119+110*Math.Sin(x*.004+j*2)+37*Math.Sin(x*.012+j)+noise)));}points.Add(new Point(1600,1100));using(var brush=new SolidBrush(Color.FromArgb(123-26*j,99-16*j,139-19*j)))g.FillPolygon(brush,points.ToArray());}}return b;}
 [STAThread] static void Main(string[] args){try{Run(args);Console.WriteLine("PASS");}catch(Exception e){if(args.Length>0){Console.WriteLine(e);Environment.ExitCode=1;}else MessageBox.Show(e.Message);}} static void Run(string[] args){System.Net.ServicePointManager.SecurityProtocol=System.Net.SecurityProtocolType.Tls12;Application.EnableVisualStyles();using(var f=new Studio()){f.dirty=false;if(args.Length==1&&args[0]=="--test"){f.CheckDesktop();f.CheckOffline();f.CheckFace();f.CheckBeauty();f.TestOverlay();f.CheckTools();f.crop.SelectedIndex=3;f.turn=1;f.Tone(5,12,-100);using(var b=f.Render(int.MaxValue))using(var ms=new MemoryStream()){if(b.Width!=1100||b.Height!=618)throw new Exception();b.Save(ms,ImageFormat.Png);ms.Position=0;using(var check=new Bitmap(ms)){var px=check.GetPixel(100,100);if(px.R!=px.G||px.G!=px.B)throw new Exception();}}f.Reset();if(f.preview.Width!=1280)throw new Exception();using(var mem=new MemoryStream()){f.preview.Save(mem,ImageFormat.Jpeg);mem.Position=0;using(var src=new Bitmap(mem)){f.SetPic(new Bitmap(src),"test");if(f.original.Width!=1280)throw new Exception();}}return;}Application.Run(f);}}
}