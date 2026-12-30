using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;
partial class Studio {
 RectangleF region=new RectangleF(0,0,1,1);
 class Settings {
  public Patch patches;public RectangleF area;
  public int rotation,aspect,brightness,contrast,saturation;
  public bool flip;
  public bool Same(Settings b){return b!=null && patches==b.patches && area==b.area && rotation==b.rotation && flip==b.flip && aspect==b.aspect && brightness==b.brightness && contrast==b.contrast && saturation==b.saturation;}
  public Rectangle Source(Bitmap photo){
   int x=Math.Max(0,Math.Min(photo.Width-1,(int)Math.Round(area.X*photo.Width)));
   int y=Math.Max(0,Math.Min(photo.Height-1,(int)Math.Round(area.Y*photo.Height)));
   int w=Math.Max(1,Math.Min(photo.Width,(int)Math.Round(area.Right*photo.Width))-x);
   int h=Math.Max(1,Math.Min(photo.Height,(int)Math.Round(area.Bottom*photo.Height))-y);
   double ratio=new[]{0d,1,.8,16d/9,9d/16}[aspect];
   if(ratio>0){if(rotation%2==1)ratio=1/ratio;
    if(w>h*ratio){int n=Math.Max(1,(int)(h*ratio));x+=(w-n)/2;w=n;}
    else {int n=Math.Max(1,(int)(w/ratio));y+=(h-n)/2;h=n;}}
   return new Rectangle(x,y,w,h);
  }
  public Bitmap Draw(Bitmap photo,int limit){
   var src=Source(photo);double scale=Math.Min(1d,(double)limit/Math.Max(src.Width,src.Height));
   var img=new Bitmap(Math.Max(1,(int)Math.Round(src.Width*scale)),Math.Max(1,(int)Math.Round(src.Height*scale)));
   try {
    float c=1+contrast/100f,s=1+saturation/100f,t=.5f*(1-c)+brightness/140f;
    var m=new ColorMatrix();float[] weights={.213f,.715f,.072f};
    for(int i=0;i<3;i++){for(int j=0;j<3;j++)m[i,j]=c*((1-s)*weights[i]+(i==j?s:0));m[4,i]=t;}
    using(var a=new ImageAttributes())using(var g=Graphics.FromImage(img)){
     if(patches==null)a.SetColorMatrix(m);a.SetWrapMode(WrapMode.TileFlipXY);g.InterpolationMode=InterpolationMode.HighQualityBicubic;
     g.DrawImage(photo,new Rectangle(0,0,img.Width,img.Height),src.X,src.Y,src.Width,src.Height,GraphicsUnit.Pixel,a);
    }
    Repair(img,src,photo,patches);
     if(patches!=null && (brightness!=0||contrast!=0||saturation!=0)){
      using(var buffer=new Bitmap(img))using(var g=Graphics.FromImage(img))using(var attr=new ImageAttributes()){
       attr.SetColorMatrix(m);g.CompositingMode=CompositingMode.SourceCopy;g.DrawImage(buffer,new Rectangle(Point.Empty,img.Size),0,0,img.Width,img.Height,GraphicsUnit.Pixel,attr);
      }
     }
     img.RotateFlip((RotateFlipType)(rotation+(flip?4:0)));return img;
   }catch{img.Dispose();throw;}
  }
 }
 Settings CaptureState(){return new Settings{patches=faces,area=region,rotation=turn,flip=mirror,aspect=crop.SelectedIndex,brightness=bars[0].Value,contrast=bars[1].Value,saturation=bars[2].Value};}
 Bitmap Render(int limit){return CaptureState().Draw(original,limit);}
 List<Settings> history=new List<Settings>();int step=-1;Settings saved;
 Button undo,redo,select,compare;bool restoring,sliding,selecting,dragging;Point anchor;Rectangle selection;Bitmap before;
 void SetupTools(Panel frame){
  var help=new ToolTip();
  var strip=new Panel{Dock=DockStyle.Top,Height=54};frame.Padding=new Padding(15,10,15,0);frame.Controls.Add(strip);
  undo=Btn(strip,"撤销",0,3,70,()=>MoveStep(-1));redo=Btn(strip,"重做",76,3,70,()=>MoveStep(1));
  select=Btn(strip,"自由裁剪",152,3,102,()=>SelectMode(!selecting));
  compare=Btn(strip,"按住看原图",260,3,130,()=>{});
  help.SetToolTip(undo,"撤销上一步  Ctrl+Z");help.SetToolTip(redo,"重做  Ctrl+Y");help.SetToolTip(select,"拖动框选，松开裁剪；Esc 取消");
  compare.MouseDown+=(s,e)=>{if(e.Button==MouseButtons.Left){SelectMode(false);view.Image=before;status.Text="原图   /   松开返回";}};
  compare.MouseUp+=(s,e)=>After();compare.MouseCaptureChanged+=(s,e)=>{if(!compare.Capture)After();};
  foreach(var b in bars){b.MouseDown+=(s,e)=>sliding=true;b.MouseCaptureChanged+=(s,e)=>{if(!((TrackBar)s).Capture)EndSlide();};b.MouseUp+=(s,e)=>EndSlide();}
  KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Escape)SelectMode(false);if(!e.Control||tabs.SelectedIndex!=0)return;
   if(e.KeyCode==Keys.Z||e.KeyCode==Keys.Y){e.SuppressKeyPress=true;MoveStep(e.KeyCode==Keys.Y||e.Shift?1:-1);}};
  view.MouseDown+=(s,e)=>{if(!busy && selecting && e.Button==MouseButtons.Left && DisplayRect().Contains(e.Location)){anchor=e.Location;dragging=true;view.Capture=true;}};
  view.MouseMove+=(s,e)=>{if(dragging)UpdateSelection(e.Location);};
  view.MouseUp+=(s,e)=>{if(!dragging)return;UpdateSelection(e.Location);dragging=false;view.Capture=false;
   if(selection.Width>=5 && selection.Height>=5){if(beautyPick){var area=Map(selection,DisplayRect());Safe(()=>BeautyDialog(area));return;}if(picking){AddFace(Map(selection,DisplayRect()));return;}region=Map(selection,DisplayRect());changing=true;crop.SelectedIndex=0;changing=false;RefreshPic();}};
  view.Paint+=(s,e)=>{if(!dragging || selection.IsEmpty)return;using(var mask=new Region(DisplayRect()))using(var ink=new SolidBrush(Color.FromArgb(145,0,0,0))){mask.Exclude(selection);e.Graphics.FillRegion(ink,mask);}e.Graphics.DrawRectangle(Pens.White,selection);};
  view.Resize+=(s,e)=>{if(selecting)SelectMode(false);};
 }
 void After(){view.Image=preview;ShowSize();}
 void ShowSize(){var r=CaptureState().Source(original);status.Text=title+"    /    "+(turn%2==0?r.Width:r.Height)+" × "+(turn%2==0?r.Height:r.Width)+" px"+(dirty?"    ·    未保存":"");}
 void EndSlide(){if(sliding){sliding=false;Record();}}
 void NewHistory(){history.Clear();step=-1;saved=CaptureState();Record();if(before!=null)before.Dispose();before=Render(1280);}
 void Record(){var cur=CaptureState();if(!restoring&&!sliding&&(step<0||!cur.Same(history[step]))){history.RemoveRange(step+1,history.Count-step-1);history.Add(cur);if(history.Count>101)history.RemoveAt(0);step=history.Count-1;}
  undo.Enabled=step>0;redo.Enabled=step+1<history.Count;dirty=!cur.Same(saved);ShowSize();ScheduleDraft();}
 void MoveStep(int d){if(busy||step+d<0||step+d>=history.Count)return;step+=d;var cur=history[step];restoring=true;changing=true;
  try{faces=cur.patches;region=cur.area;turn=cur.rotation;mirror=cur.flip;crop.SelectedIndex=cur.aspect;Tone(cur.brightness,cur.contrast,cur.saturation);}finally{restoring=false;changing=false;}}
 void RefreshPic(){if(changing)return;SelectMode(false);var old=preview;view.Image=preview=Render(1280);if(old!=null)old.Dispose();Record();}
 void SelectMode(bool on){if(on&&busy)return;beautyPick=false;beautyButton.Text="框选美颜";picking=false;faceButton.Text="框选人脸修复";selecting=on;dragging=false;selection=Rectangle.Empty;view.Cursor=on?Cursors.Cross:Cursors.Default;select.Text=on?"取消裁剪":"自由裁剪";select.BackColor=on?Color.Teal:Color.FromArgb(54,68,89);view.Invalidate();if(on)status.Text="在图片上拖出矩形，松开完成裁剪   ·   Esc 取消";else if(preview!=null)ShowSize();}
 Rectangle DisplayRect(){float z=Math.Min((float)view.Width/preview.Width,(float)view.Height/preview.Height);int w=(int)(preview.Width*z),h=(int)(preview.Height*z);return new Rectangle((view.Width-w)/2,(view.Height-h)/2,w,h);}
 void UpdateSelection(Point p){selection=Rectangle.Intersect(DisplayRect(),Rectangle.FromLTRB(Math.Min(anchor.X,p.X),Math.Min(anchor.Y,p.Y),Math.Max(anchor.X,p.X),Math.Max(anchor.Y,p.Y)));view.Invalidate();}
 RectangleF Map(Rectangle box,Rectangle screen){
  Rectangle src=CaptureState().Source(original);float x=(box.X-screen.X)/(float)screen.Width,y=(box.Y-screen.Y)/(float)screen.Height,w=box.Width/(float)screen.Width,h=box.Height/(float)screen.Height;
  if(mirror)x=1-x-w;
  for(int i=0;i<turn;i++){float tmp=x;x=y;y=1-tmp-w;tmp=w;w=h;h=tmp;}
  return new RectangleF((src.X+x*src.Width)/original.Width,(src.Y+y*src.Height)/original.Height,w*src.Width/original.Width,h*src.Height/original.Height);
 }
 static void Encode(Bitmap b,Stream output,bool jpeg){if(!jpeg){b.Save(output,ImageFormat.Png);return;}
  using(var jpg=new Bitmap(b.Width,b.Height,PixelFormat.Format24bppRgb)){using(var g=Graphics.FromImage(jpg)){g.Clear(Color.White);g.DrawImageUnscaled(b,0,0);}jpg.Save(output,ImageFormat.Jpeg);}}
 static void Export(Bitmap b,string path,bool jpeg,bool overwrite){string tmp=Path.Combine(Path.GetDirectoryName(path),Guid.NewGuid().ToString("N")+".tmp");
  try{using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write))Encode(b,stream,jpeg);
   if(overwrite&&File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
  }finally{if(File.Exists(tmp))File.Delete(tmp);}}
 void Save(){using(var d=new SaveFileDialog{Filter="PNG 图片|*.png|JPEG 图片|*.jpg;*.jpeg",FileName="NewPhoto-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"),AddExtension=true})if(d.ShowDialog()==DialogResult.OK){
  string ext=Path.GetExtension(d.FileName).ToLowerInvariant();if(ext!=".png"&&ext!=".jpg"&&ext!=".jpeg")throw new Exception("请选择 PNG 或 JPG 文件名。");
  using(var b=Render(int.MaxValue))Export(b,d.FileName,ext!=".png",true);saved=CaptureState();dirty=false;RememberExport(d.FileName);status.Text="已保存   ·   "+d.FileName;}}
 static string ConvertOne(Settings settings,string file,string dest,int number,bool jpeg,int limit){
  string path=Path.Combine(dest,number.ToString("D3")+"-"+Path.GetFileNameWithoutExtension(file)+(jpeg?".jpg":".png"));
  using(var photo=Decode(file))using(var result=settings.Draw(photo,limit))Export(result,path,jpeg,false);return path;
 }
 void Batch(){if(busy)return;string[] files;string dest;bool jpeg;int limit;
  using(var open=new OpenFileDialog{Title="选择要套用当前编辑的照片（可多选）",Multiselect=true,Filter="图片|*.png;*.jpg;*.jpeg;*.bmp"}){if(open.ShowDialog(this)!=DialogResult.OK)return;files=open.FileNames;}
  using(var options=new Form{Text="批量导出",StartPosition=FormStartPosition.CenterParent,BackColor=side,ForeColor=Color.White,Font=Font,ClientSize=new Size(430,270),FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false}){
   Txt(options,"共 "+files.Length+" 张，套用当前调色、旋转和裁剪。\n不套用美颜和人脸修复；自由裁剪按相对位置应用。",20,12,392,65);
   var format=new ComboBox{Left=20,Top=92,Width=181,DropDownStyle=ComboBoxStyle.DropDownList};format.Items.AddRange(new[]{"PNG · 保留透明","JPG · 白底"});format.SelectedIndex=0;options.Controls.Add(format);
   var size=new ComboBox{Left=214,Top=92,Width=195,DropDownStyle=ComboBoxStyle.DropDownList};size.Items.AddRange(new[]{"保持尺寸","长边不超过 2048 px","长边不超过 1280 px","长边不超过 800 px"});size.SelectedIndex=0;options.Controls.Add(size);
   Txt(options,"将在所选位置新建文件夹，不改动原图。",20,135,385,45);Btn(options,"选择位置并导出",20,199,389,()=>options.DialogResult=DialogResult.OK,true);
   if(options.ShowDialog(this)!=DialogResult.OK)return;jpeg=format.SelectedIndex==1;limit=new[]{int.MaxValue,2048,1280,800}[size.SelectedIndex];}
  using(var folder=new FolderBrowserDialog{Description="选择批量导出的保存位置"}){if(folder.ShowDialog(this)!=DialogResult.OK)return;dest=Path.Combine(folder.SelectedPath,"NewPhoto-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));}
  var settings=CaptureState();settings.patches=null;var failed=new List<string>();bool stop=false;
  using(var progress=new Form{Text="批量导出",StartPosition=FormStartPosition.CenterParent,BackColor=side,ForeColor=Color.White,Font=Font,ClientSize=new Size(414,154),FormBorderStyle=FormBorderStyle.FixedDialog,ControlBox=false}){
   var label=Txt(progress,"准备中…",18,8,380,60);var cancel=Btn(progress,"停止后续导出",18,92,376,()=>stop=true);
   progress.Shown+=async (s,e)=>{try{Directory.CreateDirectory(dest);int n=0;
    foreach(string item in files){if(stop)break;n++;label.Text=n+" / "+files.Length+"    "+Path.GetFileName(item);
     try{await Task.Run(()=>ConvertOne(settings,item,dest,n,jpeg,limit));}catch(Exception ex){failed.Add(Path.GetFileName(item)+"："+ex.Message);}}
    cancel.Enabled=false;MessageBox.Show(progress,"成功 "+(n-failed.Count)+" 张，失败 "+failed.Count+" 张，未处理 "+(files.Length-n)+" 张。\n"+dest+"\n"+string.Join("\n",failed.GetRange(0,Math.Min(3,failed.Count))),"批量导出");
   }catch(Exception ex){MessageBox.Show(progress,ex.Message);}finally{progress.Close();}};progress.ShowDialog(this);}
 }
 void CheckTools(){
  sliding=true;Tone(3,0,0);Tone(6,4,0);Tone(10,12,4);EndSlide();MoveStep(-1);if(dirty||bars[0].Value!=0)throw new Exception("undo");MoveStep(1);if(!dirty||bars[0].Value!=10)throw new Exception("redo");
  MoveStep(-1);Tone(-2,0,0);if(redo.Enabled)throw new Exception("history branch");
  Reset();turn=1;mirror=true;region=Map(new Rectangle(0,0,50,25),new Rectangle(0,0,100,100));RefreshPic();
  if(region.X!=0||region.Y!=0)throw new Exception("mapped coordinates");
  using(var b=Render(int.MaxValue))if(b.Width!=550||b.Height!=400)throw new Exception("crop");Reset();
  string dir=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
  try{string file=Path.Combine(dir,"sample.png");Export(original,file,false,false);
   string output=ConvertOne(CaptureState(),file,dir,1,true,800);using(var b=Decode(output))if(b.Width!=800||b.Height!=550)throw new Exception("batch size");
   string png=ConvertOne(CaptureState(),file,dir,1,false,800);using(var check=Decode(png))if(check.Width!=800)throw new Exception("PNG size");
   try{ConvertOne(CaptureState(),file,dir,1,true,800);throw new Exception("overwrite");}catch(IOException){}
   using(var b=Decode(file))if(b.Width!=1600)throw new Exception("original changed");
  }finally{Directory.Delete(dir,true);}NewHistory();
 }
}
