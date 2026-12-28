using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using System.Runtime.InteropServices;
partial class Studio {
 class Patch {public byte[] png;public bool beauty;public int smooth,light,rose;public RectangleF rect;public float amount;public Patch previous;}
 Patch faces;bool picking;Button faceButton;ComboBox intensity;
 void FaceTools(Control panel){
  faceButton=Btn(panel,"框选人脸修复",18,462,149,()=>{
   if(busy)return;if(picking){SelectMode(false);return;}
   SelectMode(true);picking=true;select.Text="取消选择";faceButton.Text="取消框选";
   status.Text="拖框包住整张脸，松开修复 · Esc 取消 · Ctrl+Z 撤销";
  },true);
  intensity=new ComboBox{Left=175,Top=467,Width=97,DropDownStyle=ComboBoxStyle.DropDownList};intensity.Items.AddRange(new[]{"轻柔","标准","加强"});intensity.SelectedIndex=1;panel.Controls.Add(intensity);
  Txt(panel,"离线降噪与轮廓增强 · 先选强度再框选\n仅处理当前照片，不用于批量导出。",18,502,255,52);
  Btn(panel,"恢复原图",18,558,254,Reset);
 }
 void AddFace(RectangleF rect){faces=new Patch{rect=rect,amount=new[]{.55f,1f,1.45f}[intensity.SelectedIndex],previous=faces};RefreshPic();}
 static void Repair(Bitmap b,Rectangle src,Bitmap photo,Patch last){
  if(last==null)return;
  if(last.previous!=null)Repair(b,src,photo,last.previous);
  if(last.png!=null){Overlay(b,src,photo,last);return;}var r=last.rect;double sx=(double)b.Width/src.Width,sy=(double)b.Height/src.Height;
  double left=(r.X*photo.Width-src.X)*sx,top=(r.Y*photo.Height-src.Y)*sy,w=r.Width*photo.Width*sx,h=r.Height*photo.Height*sy;
  int x0=Math.Max(0,(int)left),y0=Math.Max(0,(int)top),x1=Math.Min(b.Width,(int)Math.Ceiling(left+w)),y1=Math.Min(b.Height,(int)Math.Ceiling(top+h));
  if(x1-x0<5||y1-y0<5)return;
  var data=b.LockBits(Rectangle.FromLTRB(x0,y0,x1,y1),ImageLockMode.ReadWrite,PixelFormat.Format32bppArgb);
  try{
   int width=x1-x0,height=y1-y0,len=width*4,rad=Math.Max(2,Math.Min(7,(int)(w/170)));
   byte[][] lines=new byte[2*rad+1][];for(int i=0;i<lines.Length;i++)lines[i]=new byte[len];byte[] dst=new byte[len];
   for(int row=0;row<height;row++){
    Marshal.Copy(IntPtr.Add(data.Scan0,row*data.Stride),lines[row%lines.Length],0,len);
    if(row<2*rad)continue;int y=row-rad;
    var mid=lines[y%lines.Length];var up=lines[(y-1)%lines.Length];var down=lines[(y+1)%lines.Length];var farUp=lines[(row-2*rad)%lines.Length];var farDown=lines[row%lines.Length];
    Buffer.BlockCopy(mid,0,dst,0,len);double dy=2*(y+y0+.5-top)/h-1;
    for(int x=rad;x<width-rad;x++){
     double dx=2*(x+x0+.5-left)/w-1;double blend=Math.Min(1,(1-dx*dx-dy*dy)*2.8)*last.amount;
     int p=x*4;if(blend<=0||mid[p+3]<250)continue;
     for(int c=p;c<p+3;c++){
      int v=mid[c];double near=(mid[c-4]+mid[c+4]+up[c]+down[c])*.25;
      double far=(mid[c-4*rad]+mid[c+4*rad]+farUp[c]+farDown[c])*.25;
      if(last.beauty){dst[c]=Beautify(v,near,far,c-p,blend,dx,dy,last);continue;}double edge=near-far;double smooth=(near-v)*.65/(1+Math.Abs(edge)/8+Math.Abs(v-near)/24);
      double detail=Math.Max(-14,Math.Min(14,edge*.55));
      dst[c]=(byte)Math.Max(0,Math.Min(255,Math.Round(v+blend*(smooth+detail))));
     }
    }
    Marshal.Copy(dst,0,IntPtr.Add(data.Scan0,y*data.Stride),len);
   }
  }finally{b.UnlockBits(data);}
 }
 void CheckFace(){
  using(var sample=new Bitmap(120,120)){
   using(var g=Graphics.FromImage(sample))g.Clear(Color.Gray);sample.SetPixel(60,60,Color.FromArgb(158,158,158));sample.SetPixel(8,8,Color.Red);
   SetPic(new Bitmap(sample),"test");AddFace(new RectangleF(.2f,.2f,.6f,.6f));
   using(var output=Render(int.MaxValue))if(output.GetPixel(60,60).R>=158||output.GetPixel(8,8).ToArgb()!=Color.Red.ToArgb())throw new Exception("face mask");
   MoveStep(-1);if(faces!=null||dirty)throw new Exception("undo repair");MoveStep(1);if(faces==null||!dirty)throw new Exception("redo repair");
   Reset();if(faces!=null)throw new Exception("reset repair");
  }SetPic(Demo(),"示例 · 日落山谷");
 }
}
