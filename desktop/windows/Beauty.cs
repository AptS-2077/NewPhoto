using System;
using System.Drawing;
using System.Windows.Forms;
partial class Studio {
 bool beautyPick; Button beautyButton;
 void SetupBeauty(Control p){
  Btn(p,"智能美颜",18,408,123,Portrait,true);beautyButton=Btn(p,"框选美颜",149,408,123,()=>{
   if(busy)return;if(beautyPick){SelectMode(false);return;}
   SelectMode(true);beautyPick=true;select.Text="取消选择";beautyButton.Text="取消美颜框选";
   status.Text="拖框包住一张脸，松开调节磨皮、提亮和红润 · Esc 取消";
  },true);
 }
 static byte Beautify(int v,double near,double far,int channel,double mask,double dx,double dy,Patch patch){
  double delta=near-v,edge=Math.Abs(delta)+Math.Abs(near-far);
  double smooth=(.78*delta+.22*(far-v))*patch.smooth/(100+edge*edge*.18);
  double light=patch.light*.28*v*(255-v)/16256.0;
  double cheek=Math.Abs(dx)-.42;double y=dy-.17;
  double blush=patch.rose*Math.Max(0,1-4*cheek*cheek-7*y*y)*(channel==2?.27:channel==1?-.065:.025);
  return (byte)Math.Max(0,Math.Min(255,Math.Round(v+mask*(smooth+light+blush))));
 }
 void BeautyDialog(RectangleF rect){
  SelectMode(false);var state=CaptureState();Bitmap temp=null;
  using(var dialog=new Form{Text="离线美颜",Font=Font,BackColor=side,ForeColor=Color.White,ClientSize=new Size(292,389),StartPosition=FormStartPosition.Manual,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,ShowInTaskbar=false})
  using(var timer=new Timer{Interval=90}){
   var bounds=Screen.FromControl(this).WorkingArea;var pos=tabs.PointToScreen(Point.Empty);
   dialog.Location=new Point(Math.Max(bounds.Left,Math.Min(pos.X,bounds.Right-dialog.Width)),Math.Max(bounds.Top,Math.Min(pos.Y,bounds.Bottom-dialog.Height)));
   var sliders=new TrackBar[3];string[] names={"磨皮","提亮","红润"};
   Func<Patch> current=()=>new Patch{rect=rect,amount=1,beauty=true,smooth=sliders[0].Value,light=sliders[1].Value,rose=sliders[2].Value,previous=faces};
   for(int i=0;i<3;i++){
    int k=i;var l=Txt(dialog,names[k]+"   0",15,54+i*75,255,26);
    var t=sliders[k]=new TrackBar{Left=9,Top=81+i*75,Width=272,Maximum=100,TickStyle=TickStyle.None};dialog.Controls.Add(t);
    t.ValueChanged+=(s,e)=>{l.Text=names[k]+"   "+t.Value;timer.Stop();timer.Start();};
   }
   Action<int,int,int> preset=(a,b,c)=>{sliders[0].Value=a;sliders[1].Value=b;sliders[2].Value=c;};
   Btn(dialog,"自然",14,9,82,()=>preset(42,18,12));Btn(dialog,"清透",104,9,82,()=>preset(58,38,9));Btn(dialog,"好气色",194,9,83,()=>preset(35,21,42));
   var compareBtn=Btn(dialog,"按住看美颜前",14,274,263,()=>{});
   compareBtn.MouseDown+=(s,e)=>view.Image=preview;compareBtn.MouseUp+=(s,e)=>view.Image=temp??preview;compareBtn.MouseCaptureChanged+=(s,e)=>{if(!compareBtn.Capture)view.Image=temp??preview;};
   dialog.CancelButton=Btn(dialog,"取消",14,333,125,()=>dialog.DialogResult=DialogResult.Cancel);
   dialog.AcceptButton=Btn(dialog,"应用美颜",150,333,127,()=>dialog.DialogResult=DialogResult.OK,true);
   timer.Tick+=(s,e)=>{timer.Stop();state.patches=current();var old=temp;temp=state.Draw(original,1280);if(!compareBtn.Capture)view.Image=temp;if(old!=null)old.Dispose();};
   preset(42,18,12);bool apply=false;
   try{apply=dialog.ShowDialog(this)==DialogResult.OK;}finally{timer.Stop();view.Image=preview;if(temp!=null)temp.Dispose();}
   if(apply && (sliders[0].Value+sliders[1].Value+sliders[2].Value)>0){faces=current();RefreshPic();}
  }
 }
 void CheckBeauty(){
  using(var b=new Bitmap(100,100)){
   using(var g=Graphics.FromImage(b))g.Clear(Color.FromArgb(160,130,110));b.SetPixel(50,50,Color.FromArgb(175,145,125));SetPic(new Bitmap(b),"beauty");
   faces=new Patch{rect=new RectangleF(.1f,.1f,.8f,.8f),beauty=true,amount=1,smooth=95};RefreshPic();
   if(preview.GetPixel(50,50).R>=175)throw new Exception("smoothing");
   faces=new Patch{rect=faces.rect,beauty=true,amount=1,light=40,rose=65,previous=faces};RefreshPic();
   using(var result=Render(int.MaxValue)){if(result.GetPixel(33,57).R<=result.GetPixel(50,35).R||result.GetPixel(50,35).G<=130||result.GetPixel(4,4)!=b.GetPixel(4,4))throw new Exception("beauty mask");}
   MoveStep(-1);MoveStep(-1);if(dirty||faces!=null)throw new Exception("beauty history");MoveStep(1);if(!faces.beauty)throw new Exception("beauty redo");
  }SetPic(Demo(),"示例 · 日落山谷");
 }
}
