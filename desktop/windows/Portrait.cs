using System;
using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using System.Diagnostics;
partial class Studio {
 static readonly string home=AppDomain.CurrentDomain.BaseDirectory;
 static void Overlay(Bitmap b,Rectangle src,Bitmap photo,Patch patch){
  var r=patch.rect;float x=(r.X*photo.Width-src.X)*b.Width/src.Width,y=(r.Y*photo.Height-src.Y)*b.Height/src.Height;
  using(var input=new MemoryStream(patch.png))using(var pic=new Bitmap(input))using(var g=Graphics.FromImage(b)){
   g.CompositingMode=System.Drawing.Drawing2D.CompositingMode.SourceCopy;
   g.DrawImage(pic,new RectangleF(x,y,r.Width*photo.Width*b.Width/src.Width,r.Height*photo.Height*b.Height/src.Height));
  }
 }
 [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
 void Portrait(){
  if(busy)return;SelectMode(false);
  string dir=Path.Combine(Path.GetTempPath(),"NewPhoto-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
  try{UseWaitCursor=true;status.Text="正在启动离线智能美颜…";status.Refresh();
   var state=CaptureState();state.brightness=state.contrast=state.saturation=0;
   using(var image=state.Draw(original,int.MaxValue)){
    image.Save(Path.Combine(dir,"input.png"),ImageFormat.Png);
    var info=new ProcessStartInfo(Environment.GetEnvironmentVariable("NEWPHOTO_PYTHON") ?? Path.Combine(home,@".venv\Scripts\python.exe"),"-I \""+Path.Combine(home,"portrait_local.py")+"\""){WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true};
    if(File.Exists(EnginePath())){info.FileName=EnginePath();info.Arguments="portrait";}
    UseWaitCursor=false;
    using(var proc=Process.Start(info))using(var wait=new Form{Text="NewPhoto",Font=Font,BackColor=side,ForeColor=Color.White,StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(398,126),ControlBox=false,FormBorderStyle=FormBorderStyle.FixedDialog})using(var timer=new Timer{Interval=300}){
     Txt(wait,"正在使用离线美颜，请在独立窗口应用或取消。",12,8,375,46);
     Btn(wait,"切换到美颜窗口",16,66,366,()=>{if(!proc.HasExited){proc.Refresh();if(proc.MainWindowHandle!=IntPtr.Zero)SetForegroundWindow(proc.MainWindowHandle);}});
     timer.Tick+=(s,e)=>{if(proc.HasExited){timer.Stop();wait.Close();}};timer.Start();wait.ShowDialog(this);proc.WaitForExit();if(proc.ExitCode!=0)throw new Exception("离线组件启动或处理失败，请检查本机模型和运行环境。可继续使用框选美颜。");}
    string pos=Path.Combine(dir,"pos.txt");if(!File.Exists(pos))return;
    var xy=File.ReadAllText(pos).Split(',');int x=int.Parse(xy[0]),y=int.Parse(xy[1]);
    using(var result=new Bitmap(Path.Combine(dir,"result.png"))){
     Rectangle bounds=new Rectangle(x,y,result.Width,result.Height);var area=Map(bounds,new Rectangle(Point.Empty,image.Size));
     using(var cut=image.Clone(bounds,PixelFormat.Format32bppArgb))using(var ms=new MemoryStream()){
      using(var g=Graphics.FromImage(cut)){g.DrawImageUnscaled(result,0,0);}
      var bytes=new byte[cut.Width*4];var alpha=new byte[bytes.Length];var rc=new Rectangle(Point.Empty,cut.Size);
      var a=image.LockBits(bounds,ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);var c=cut.LockBits(rc,ImageLockMode.ReadWrite,PixelFormat.Format32bppArgb);
      try{for(int row=0;row<cut.Height;row++){
       var dest=IntPtr.Add(c.Scan0,row*c.Stride);System.Runtime.InteropServices.Marshal.Copy(dest,bytes,0,bytes.Length);System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(a.Scan0,row*a.Stride),alpha,0,alpha.Length);
       for(int i=3;i<bytes.Length;i+=4)bytes[i]=alpha[i];System.Runtime.InteropServices.Marshal.Copy(bytes,0,dest,bytes.Length);
      }}finally{cut.UnlockBits(c);image.UnlockBits(a);}
      cut.RotateFlip((RotateFlipType)(mirror?turn+4:(4-turn)%4));cut.Save(ms,ImageFormat.Png);faces=new Patch{png=ms.ToArray(),previous=faces,rect=area};RefreshPic();
     }
    }
   }
  }finally{UseWaitCursor=false;ShowSize();Directory.Delete(dir,true);}
 }
 void TestOverlay(){using(var piece=new Bitmap(32,32))using(var ms=new MemoryStream()){
  using(var g=Graphics.FromImage(piece))g.Clear(Color.Lime);piece.Save(ms,ImageFormat.Png);faces=new Patch{png=ms.ToArray(),rect=new RectangleF(.2f,.2f,.2f,.2f)};RefreshPic();
  if(preview.GetPixel(330,240).G<240)throw new Exception("overlay");MoveStep(-1);if(faces!=null)throw new Exception("undo portrait");NewHistory();}}
}
