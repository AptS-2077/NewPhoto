from concurrent.futures import ThreadPoolExecutor
import os,sys,pathlib
os.environ['ORT_DISABLE_TELEMETRY']='1'
import cv2 as cv,numpy as np,onnxruntime as ort
from PIL import Image,ImageTk
import tkinter as tk
from tkinter import ttk,messagebox
cv.setNumThreads(2)
ort.disable_telemetry_events()
opt=ort.SessionOptions(); opt.intra_op_num_threads=2
net=ort.InferenceSession(os.getenv('NEWPHOTO_LANDMARK_MODEL') or str(pathlib.Path(__file__).resolve().parent/'models/2d106det.onnx'),opt,providers=['CPUExecutionProvider'])
labels=['磨皮','提亮','瘦脸','小脸','大眼','亮眼','淡化痘印','淡化色斑','淡黑眼圈','淡化皱纹','淡法令纹','牙齿美白','口红','腮红']
presets=[[36,16,14,8,12,20,22,14,27,20,22,22,18,16],[54,30,23,15,19,32,38,30,39,33,30,34,32,22],[22,10,0,0,0,12,10,8,16,12,12,15,0,0]]
def detect(im):
 s=min(1,1600/max(im.shape[:2])); gray=cv.equalizeHist(cv.cvtColor(cv.resize(im,None,fx=s,fy=s),cv.COLOR_BGR2GRAY)); boxes=cv.CascadeClassifier(cv.data.haarcascades+'haarcascade_frontalface_default.xml').detectMultiScale(gray,1.09,5,minSize=(38,38));return sorted([tuple(np.rint(b/s).astype(int)) for b in boxes],key=lambda b:-b[2])
def points(im,box):
 x,y,w,h=box;a=192/(1.5*max(w,h));M=np.array([[a,0,96-a*(x+w/2)],[0,a,96-a*(y+h/2)]])
 p=net.run(None,{'data':cv.dnn.blobFromImage(cv.warpAffine(im,M,(192,192)),swapRB=True)})[0].reshape(-1,2)
 return p*96/a+np.array([x+w/2,y+h/2],np.float32)
def edit(im,p,vals,spots,tint):
 sm,light,slim,small,big,eye,acne,freckle,dark,wrinkle,fold,white,lip,blush=np.float32(vals)/100
 if not any(vals) and not spots:return im.copy()
 h,w=im.shape[:2];d=max(12,np.linalg.norm(p[34]-p[88]));Y,X=np.mgrid[:h,:w].astype('f');base=im.copy()
 if spots:
  mask=np.zeros((h,w),np.uint8)
  for x,y in spots:cv.circle(mask,(int(x*w),int(y*h)),max(2,int(d*.037)),255,-1)
  base=cv.inpaint(base,mask,max(2,d*.04),cv.INPAINT_TELEA)
 def blur(a,r):return cv.GaussianBlur(a,(0,0),max(.65,d*r))
 def poly(ids):
  m=np.zeros((h,w),'f');cv.fillConvexPoly(m,cv.convexHull(p[ids].astype('i')),1);return m
 def oval(q,a,b):return np.maximum(0,1-((X-q[0])/(a*d))**2-((Y-q[1])/(b*d))**2)**2
 face=poly(list(range(33)));cv.fillConvexPoly(face,cv.convexHull(np.vstack([p[:33],p[[48,49,103,104]]+(p[72]-p[80])*.67]).astype('i')),1)
 eyes=poly(list(range(33,43)))+poly(list(range(87,97)));mouth=poly(list(range(52,72)));inside=poly([65,66,62,70,69,57,60,54]);brows=poly(list(range(43,52)))+poly(list(range(97,106)))
 skin=blur(face,.065)*(1-blur(cv.dilate(np.clip(eyes+mouth+brows,0,1),np.ones((max(3,int(d*.08)|1),)*2,'uint8')),.035));f=base.astype('f');gray=cv.cvtColor(base,cv.COLOR_BGR2GRAY).astype('f');soft=cv.bilateralFilter(base,9,38,5).astype('f');low=blur(f,.062);diff=cv.cvtColor(low,cv.COLOR_BGR2GRAY)-gray
 def mix(target,m):
  nonlocal f
  f=f+(target-f)*np.clip(m,0,1)[:,:,None]
 mix(soft,sm*skin*.94);mix(low,skin*(acne*np.clip((f[:,:,2]-f[:,:,1]-24)/28,0,1)*np.clip(diff/12,0,1)+freckle*np.clip((diff-5)/17,0,1))*.93)
 mix(low,skin*wrinkle*np.clip(diff/13,0,1)*.76);mix(255,skin*light*.225)
 unit=(p[80]-p[72])/d
 for i,j,k in [(34,77,52),(88,83,61)]:
  under=oval(p[i]+unit*d*.22,.39,.21);mix(low+18,under*skin*dark*.92)
  m=np.zeros((h,w),'f');cv.line(m,tuple(p[j].astype(int)),tuple((p[k]*1.18-p[86]*.18).astype(int)),1,max(2,int(.13*d)));mix(low+12,blur(m,.07)*fold*skin)
  mix(np.array([130,119,234],'f'),skin*oval(p[i]+unit*d*.51,.48,.36)*blush*.52)
 mix(f*1.13+17,blur(eyes,.018)*eye);mix(np.array([[100,58,207],[91,99,237],[135,64,168]][tint],'f'),blur(np.maximum(0,mouth-inside),.016)*lip*.78)
 mix(255,blur(inside,.012)*white*np.clip((gray-100)/68,0,1)*np.clip(1-(f[:,:,2]-f[:,:,1])/55,0,1)*.68)
 mx=X.copy();my=Y.copy();center=p[86];scale=small*.095*oval(center,1.7,2.2);mx+=(X-center[0])*scale;my+=(Y-center[1])*scale
 for i,j in [(34,3),(88,19)]:
  a=oval(p[i],.49,.38)*big*.34;mx-=(X-p[i,0])*a;my-=(Y-p[i,1])*a
  b=oval(p[j],.68,.8)*slim*.17;mx+=(p[j,0]-center[0])*b;my+=(p[j,1]-center[1])*b
 fade=np.clip(np.minimum(np.minimum(X,w-1-X),np.minimum(Y,h-1-Y))/(.17*d),0,1)
 result=cv.remap(np.clip(f,0,255).astype('uint8'),np.float32(X+(mx-X)*fade),np.float32(Y+(my-Y)*fade),cv.INTER_LINEAR,borderMode=cv.BORDER_REFLECT)
 return np.rint(base+(result.astype('f')-base)*fade[:,:,None]).astype('uint8')
def prepare(im,box):
 x,y,w,h=box;m=int(max(w,h)*.42);x0=max(0,x-m);y0=max(0,y-m);roi=im[y0:y+h+m,x0:x+w+m];return x0,y0,roi,points(im,box)-np.float32([x0,y0])
def run():
 root=tk.Tk();
 if sys.argv[-1]=='test':root.withdraw()
 root.title('NewPhoto   /   离线智能美颜');root.configure(bg='#17202e');root.geometry('1000x700');root.minsize(740,570)
 frame=tk.Frame(root,bg='#222c3d',padx=12,pady=8);frame.pack(side='right',fill='y');canvas=tk.Canvas(root,bg='#17202e',highlightthickness=0);canvas.pack(fill='both',expand=True)
 def button(parent,text,cmd):return tk.Button(parent,text=text,command=cmd,bg='#375065',fg='white',relief='flat',padx=8,pady=4)
 def row():
  r=tk.Frame(frame,bg='#222c3d');r.pack(fill='x',pady=3);return r
 def push(r,text,cmd):
  b=button(r,text,cmd);b.pack(side='left',expand=True,fill='x',padx=2);return b
 def note(s):return tk.Label(frame,text=s,fg='#76e8ce',bg='#222c3d',justify='left')
 tip=note('');tip.pack(pady=3);top=row();pool=ThreadPoolExecutor(max_workers=1);det=pool.submit(detect,im);boxes=[];idx=0;spots=[];src=pts=x0=y0=roi=land=None;token=None;manual=False;start=None
 def show(img):
  nonlocal scale,off
  a,b=max(1,canvas.winfo_width()),max(1,canvas.winfo_height());scale=min(a/img.shape[1],b/img.shape[0]);w=max(1,int(img.shape[1]*scale));h=max(1,int(img.shape[0]*scale));off=((a-w)//2,(b-h)//2);canvas.pic=ImageTk.PhotoImage(Image.fromarray(cv.cvtColor(cv.resize(img,(w,h)),cv.COLOR_BGR2RGB)));canvas.delete('all');canvas.create_image(*off,anchor='nw',image=canvas.pic)
 scale=1;off=(0,0)
 job=pending=cached=quick=qpts=None
 generation=0;holding=False;applying=False
 def repaint(*_):
  if manual or src is None:show(im)
  elif holding or cached is None:show(src)
  else:show(cached)
 def poll():
  nonlocal job,pending,cached
  if job is not None:
   future,serial,face,low=job
   if not future.done():root.after(12,poll);return
   job=None
   if not applying and not manual and face is src and (serial==generation or low):
    try:cached=future.result();repaint()
    except Exception as e:tip.config(text=str(e)[:35])
  if pending is not None and not applying and not manual:
   serial,low=pending;pending=None
   future=pool.submit(edit,quick if low else src,qpts if low else pts,[v.get() for v in values],spots.copy(),tints.current())
   job=future,serial,src,low;root.after(12,poll)
 def schedule(low):
  nonlocal pending
  if manual or src is None or applying:return
  pending=generation,low
  if job is None:poll()
 def delay(*_):
  nonlocal token,generation
  if applying or manual or src is None:return
  generation+=1
  if token:root.after_cancel(token)
  schedule(True)
  if quick is not src:token=root.after(185,lambda:schedule(False))
 def draw(*_):delay()
 def compare_start(e):
  nonlocal holding
  holding=True;repaint()
 def compare_end(e):
  nonlocal holding
  holding=False;repaint()






 def choose(i):
  nonlocal idx,manual,src,pts,x0,y0,roi,land,quick,qpts,cached
  spots.clear();idx=i%len(boxes);manual=False;x0,y0,roi,land=prepare(im,boxes[idx]);s=min(1,690/max(roi.shape[:2]));src=cv.resize(roi,None,fx=s,fy=s);pts=land*s;cached=None;ratio=min(1,272/max(src.shape[:2]));quick=src if ratio==1 else cv.resize(src,None,fx=ratio,fy=ratio);qpts=pts*ratio;repaint();tip.config(text='当前人脸 %d / %d  ·  仅应用这一张脸'%(idx+1,len(boxes)));draw()
 def mark():
  nonlocal manual
  manual=True;tip.config(text='在图片上拖框选中整张正脸');show(im)
 def down(e):
  nonlocal start
  start=(e.x,e.y)
 def up(e):
  if start is None:return
  x,y=(np.array(start)-off)/scale;u,v=(np.array([e.x,e.y])-off)/scale
  if manual:
   x,u=sorted(np.clip([x,u],0,im.shape[1]));y,v=sorted(np.clip([y,v],0,im.shape[0]));
   if min(u-x,v-y)>=32:boxes.append((int(x),int(y),int(u-x),int(v-y)));choose(-1)
  elif 0<=u<src.shape[1] and 0<=v<src.shape[0]:spots.append((u/src.shape[1],v/src.shape[0]));draw()
 def apply():
  nonlocal applying
  if manual or src is None:return
  try:
   if max(roi.shape[:2])>2400:raise ValueError('请先将人脸区域缩小至 2400 像素以内，以减少内存占用。')
   args=roi,land,[v.get() for v in values],spots.copy(),tints.current()
   def save_result():
    out=edit(*args);cv.imencode('.png',out)[1].tofile('result.png');pathlib.Path('pos.txt').write_text('%d,%d'%(x0,y0))
   applying=True;root.attributes('-disabled',True);tip.config(text='正在按原始尺寸处理，请稍候…');future=pool.submit(save_result)
   def finish():
    nonlocal applying
    if not future.done():root.after(30,finish);return
    root.attributes('-disabled',False);applying=False
    try:future.result();root.destroy()
    except Exception as e:messagebox.showerror('未应用',str(e))
   finish()
  except Exception as e:messagebox.showerror('未应用',str(e))
 def preset(i):
  for var,val in zip(values,presets[i] if i>=0 else [0]*len(labels)):var.set(val)
  delay()
 push(top,'切换人脸',lambda:choose(idx+1) if boxes else mark());push(top,'手动框选',mark);push(top,'撤销点修',lambda:(spots.pop(),draw()) if spots else None)
 r=row();push(r,'一键美颜',lambda:preset(0));push(r,'清透',lambda:preset(1));push(r,'淡妆',lambda:preset(2));push(r,'归零',lambda:preset(-1));values=[]
 for name in labels:
  v=tk.IntVar();values.append(v);r=tk.Frame(frame,bg='#222c3d');r.pack(fill='x',expand=True);tk.Label(r,text=name,width=9,fg='white',bg='#222c3d').pack(side='left');tk.Scale(r,orient="horizontal",showvalue=False,bg="#222c3d",highlightthickness=0,from_=0,to=100,length=158,variable=v,command=delay).pack(side='left');tk.Label(r,textvariable=v,width=4,fg='#76e8ce',bg='#222c3d').pack(side='left')
 tints=ttk.Combobox(frame,state='readonly',values=['口红 · 玫瑰','口红 · 珊瑚','口红 · 梅子']);tints.current(0);tints.pack(fill='x');tints.bind('<<ComboboxSelected>>',delay);note('点击预览中的痘点或斑点可局部修补\n切换人脸会清空点修，请先应用').pack();r=row();compare=push(r,'按住对比',lambda:None);compare.bind('<ButtonPress-1>',compare_start);compare.bind('<ButtonRelease-1>',compare_end);push(r,'取消',root.destroy);push(r,'应用',apply).config(bg='#16796e');canvas.bind('<Button-1>',down);canvas.bind('<B1-Motion>',lambda e:(canvas.delete('box'),canvas.create_rectangle(*start,e.x,e.y,outline='#76e8ce',tags='box')) if manual and start else None);canvas.bind('<ButtonRelease-1>',up);canvas.bind('<Configure>',repaint);root.update_idletasks();preset(0);tip.config(text='正在本机检测人脸…');repaint()
 def ready():
  if not det.done():root.after(25,ready);return
  if manual or src is not None:return
  try:boxes.extend(det.result())
  except Exception:pass
  choose(0) if boxes else mark()
  if sys.argv[-1]=='test':
   choose(1);preset(1);draw();root.after(550,apply)
 ready()
 try:root.mainloop()
 finally:pool.shutdown(wait=True,cancel_futures=True)
if __name__=='__main__':
 if sys.argv[-1]=='test':
  im=cv.imread(os.environ['NEWPHOTO_TEST_PHOTO']);boxes=detect(im);x,y,r,p=prepare(im,boxes[0]);print('faces',len(boxes));assert np.array_equal(edit(r,p,[0]*14,[],0),r)
  for i,name in enumerate(labels):
   a=[0]*14;a[i]=70;sample=r.copy()
   if i==11:cv.fillConvexPoly(sample,cv.convexHull(p[[65,66,62,70,69,57,60,54]].astype("i")),(180,192,200))
   assert np.any(edit(sample,p,a,[],1)!=sample),i
  print('14 effects PASS');assert np.any(edit(r,p,[0]*14,[(.5,.5)],0)!=r)
  import tempfile
  from uuid import uuid4
  tmp=pathlib.Path.cwd()/uuid4().hex;tmp.mkdir(mode=0o755)
  if tmp.exists():
   prev=os.getcwd();os.chdir(tmp)
   try:run();assert cv.imread('result.png') is not None;print('preview and apply PASS')
   finally:
    os.chdir(prev)
    for f in tmp.iterdir():f.unlink()
    tmp.rmdir()
 else:
  im=cv.imdecode(np.fromfile('input.png',np.uint8),1);run()
