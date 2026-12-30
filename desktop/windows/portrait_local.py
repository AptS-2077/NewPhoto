from concurrent.futures import ThreadPoolExecutor
import os,sys,pathlib
os.environ['ORT_DISABLE_TELEMETRY']='1'
import cv2 as cv,numpy as np,onnxruntime as ort
from PIL import Image,ImageTk
import tkinter as tk
from tkinter import ttk,messagebox,simpledialog
import json,tempfile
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
def prepare_bounds(im,box):
 x,y,w,h=box;m=int(max(w,h)*.42);x0=max(0,x-m);y0=max(0,y-m);roi=im[y0:y+h+m,x0:x+w+m];return x0,y0,roi
def prepare(im,box):
 x0,y0,roi=prepare_bounds(im,box)
 return x0,y0,roi,points(im,box)-np.float32([x0,y0])
def image_point(pos, offset, displayed):
 # Normalized coordinates are independent of the quick preview resolution.
 return tuple((v-o)/size for v,o,size in zip(pos,offset,displayed))

def read_presets(path):
 if not path.exists():return {}
 items=json.loads(path.read_text(encoding='utf8'))
 if not isinstance(items,dict):raise ValueError('预设库格式错误')
 for name,pair in items.items():
  if not isinstance(pair,list) or len(pair)!=2:raise ValueError('预设格式错误：'+name)
  params,color=pair
  if not isinstance(params,list) or len(params)!=len(labels) or not all(type(v) is int and 0<=v<=100 for v in params):
   raise ValueError('预设参数错误：'+name)
  if type(color) is not int or not 0<=color<3:raise ValueError('口红色号错误：'+name)
 return items

def write_presets(path,items):
 path.parent.mkdir(parents=True,exist_ok=True)
 stream=tempfile.NamedTemporaryFile(mode='w',encoding='utf8',dir=path.parent,delete=False)
 tmp=pathlib.Path(stream.name)
 try:
  with stream:json.dump(items,stream,ensure_ascii=False)
  tmp.replace(path)
 finally:tmp.unlink(missing_ok=True)

def run():
 root=tk.Tk();
 if sys.argv[-1]=='test':
  root.withdraw()
  def fail(kind,exc,tb):
   import traceback
   traceback.print_exception(kind,exc,tb);root.destroy()
  root.report_callback_exception=fail
  root.after(20000,root.destroy)
 root.title('NewPhoto   /   离线智能美颜');root.configure(bg='#17202e');root.geometry('1000x700');root.minsize(740,570)
 frame=tk.Frame(root,bg='#222c3d',padx=12,pady=8);frame.pack(side='right',fill='y');canvas=tk.Canvas(root,bg='#17202e',highlightthickness=0);canvas.pack(fill='both',expand=True)
 def button(parent,text,cmd):return tk.Button(parent,text=text,command=cmd,bg='#375065',fg='white',relief='flat',padx=8,pady=4)
 def row():
  r=tk.Frame(frame,bg='#222c3d');r.pack(fill='x',pady=3);return r
 def push(r,text,cmd):
  b=button(r,text,cmd);b.pack(side='left',expand=True,fill='x',padx=2);return b
 def note(s):return tk.Label(frame,text=s,fg='#76e8ce',bg='#222c3d',justify='left')
 tip=note('');tip.pack(pady=3);top=row();pool=ThreadPoolExecutor(max_workers=1);det=pool.submit(detect,im);boxes=[];idx=0;spots=[];src=pts=x0=y0=roi=land=None;token=None;manual=False;start=None
 drafts={};included=set();checked=tk.BooleanVar()
 def toggle():
  if src is None or manual:checked.set(False);return
  if checked.get():included.add(idx)
  else:included.discard(idx)
  merge.config(text='合并已选 (%d)'%len(included))
 def show(img):
  nonlocal displayed,off
  a,b=max(1,canvas.winfo_width()),max(1,canvas.winfo_height());scale=min(a/img.shape[1],b/img.shape[0]);w=max(1,int(img.shape[1]*scale));h=max(1,int(img.shape[0]*scale));displayed=(w,h);off=((a-w)//2,(b-h)//2);canvas.pic=ImageTk.PhotoImage(Image.fromarray(cv.cvtColor(cv.resize(img,(w,h)),cv.COLOR_BGR2RGB)));canvas.delete('all');canvas.create_image(*off,anchor='nw',image=canvas.pic)
 displayed=(1,1);off=(0,0)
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
 def draw(*_):
  if not manual and src is not None:tip.config(text='当前人脸 %d / %d  ·  点修 %d 处'%(idx+1,len(boxes),len(spots)))
  delay()
 def compare_start(e):
  nonlocal holding
  holding=True;repaint()
 def compare_end(e):
  nonlocal holding
  holding=False;repaint()
 def remember():
  if src is not None:
   drafts[idx]=([v.get() for v in values],spots.copy(),tints.current())
 def choose(i):
  nonlocal idx,manual,src,pts,x0,y0,roi,land,quick,qpts,cached,spots
  remember()
  idx=i%len(boxes);manual=False;checked.set(idx in included)
  settings,marks,color=drafts.get(idx,(presets[0],[],0))
  spots=marks.copy();tints.current(color)
  for v,value in zip(values,settings):v.set(value)
  x0,y0,roi,land=prepare(im,boxes[idx])
  s=min(1,690/max(roi.shape[:2]));src=cv.resize(roi,None,fx=s,fy=s);pts=land*s;cached=None
  ratio=min(1,272/max(src.shape[:2]));quick=src if ratio==1 else cv.resize(src,None,fx=ratio,fy=ratio);qpts=pts*ratio
  repaint();tip.config(text='当前人脸 %d / %d  ·  点修 %d 处'%(idx+1,len(boxes),len(spots)));draw()
 def mark():
  nonlocal manual
  manual=True;tip.config(text='拖框选中整张正脸 · Esc 返回');show(im)
 def down(e):
  nonlocal start
  if not manual and src is None:return
  start=(e.x,e.y)
 def up(e):
  nonlocal start
  if start is None:return
  x,y=image_point(start,off,displayed);u,v=image_point((e.x,e.y),off,displayed);start=None
  if manual:
   x,u=sorted(np.clip([x,u],0,1)*im.shape[1]);y,v=sorted(np.clip([y,v],0,1)*im.shape[0])
   canvas.delete('box')
   if min(u-x,v-y)>=32:boxes.append((int(x),int(y),int(u-x),int(v-y)));choose(-1)
   else:tip.config(text='选区太小，请重新框选整张脸')
  elif src is not None and 0<=u<1 and 0<=v<1:
   spots.append((u,v));draw()
 def apply(all_faces=False):
  nonlocal applying
  if applying or manual or src is None:return
  try:
   remember()
   selected=sorted(included) if all_faces else [idx]
   if not selected:
    tip.config(text='请先勾选要合并的人脸');return
   if any(max(prepare_bounds(im,boxes[i])[2].shape[:2])>2400 for i in selected):
    raise ValueError('人脸区域过大，请缩小选区或先调整照片尺寸。')
   tasks=[(boxes[i],drafts[i]) for i in selected]
   def save_result():
    # Composite only the edited regions. Gaps between distant faces need not be processed.
    areas=[prepare_bounds(im,box) for box,_ in tasks]
    left=min(x for x,y,r in areas);top=min(y for x,y,r in areas)
    right=max(x+r.shape[1] for x,y,r in areas);bottom=max(y+r.shape[0] for x,y,r in areas)
    out=im[top:bottom,left:right].copy()
    for (box,params),(x,y,r) in zip(tasks,areas):
     patch=out[y-top:y-top+r.shape[0],x-left:x-left+r.shape[1]]
     patch[:]=edit(patch,points(im,box)-np.float32([x,y]),*params)
    cv.imencode('.png',out)[1].tofile('result.png')
    pathlib.Path('pos.txt').write_text('%d,%d'%(left,top))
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
 library=pathlib.Path(os.getenv('LOCALAPPDATA') or pathlib.Path.home())/'NewPhoto'/'beauty-presets.json'
 if sys.argv[-1]=='test':library=pathlib.Path.cwd()/'test-presets.json'
 def save_style():
  name=simpledialog.askstring('保存个人预设','预设名称（1～32字）',parent=root)
  if name is None:return
  name=name.strip()
  if not 1<=len(name)<=32:
   messagebox.showwarning('名称无效','请输入 1～32 个字符',parent=root);return
  try:
   items=read_presets(library)
   if name in items and not messagebox.askyesno('覆盖预设','替换「'+name+'」？',parent=root):return
   items[name]=[[v.get() for v in values],tints.current()]
   write_presets(library,items);tip.config(text='个人预设已保存')
  except (OSError,ValueError) as exc:messagebox.showerror('保存失败',str(exc),parent=root)
 def restore_style(pair):
  for v,value in zip(values,pair[0]):v.set(value)
  tints.current(pair[1]);delay()
 def remove_style(name):
  if not messagebox.askyesno('删除个人预设','删除「'+name+'」？',parent=root):return
  try:
   items=read_presets(library);items.pop(name,None);write_presets(library,items)
   tip.config(text='个人预设已删除')
  except (OSError,ValueError) as exc:messagebox.showerror('删除失败',str(exc),parent=root)
 def refresh_styles():
  menu.delete(0,'end');remove_menu.delete(0,'end')
  menu.add_command(label='保存当前参数…',command=save_style)
  try:items=read_presets(library)
  except (OSError,ValueError):
   menu.add_command(label='预设库读取失败',state='disabled');return
  if items:
   menu.add_cascade(label='删除预设',menu=remove_menu);menu.add_separator()
  for name,pair in sorted(items.items()):
   menu.add_command(label=name,command=lambda pair=pair:restore_style(pair))
   remove_menu.add_command(label=name,command=lambda name=name:remove_style(name))
 styles=tk.Frame(frame,bg='#222c3d');styles.pack(fill='x')
 tints=ttk.Combobox(styles,state='readonly',width=13,values=['口红 · 玫瑰','口红 · 珊瑚','口红 · 梅子']);tints.current(0);tints.pack(side='left',fill='x',expand=True);tints.bind('<<ComboboxSelected>>',delay)
 picker=ttk.Menubutton(styles,text='个人预设');picker.pack(side='right')
 menu=tk.Menu(picker,tearoff=False,postcommand=refresh_styles);picker.config(menu=menu)
 remove_menu=tk.Menu(menu,tearoff=False)
 note('点击预览点修 · 切换人脸保留设置').pack()
 tk.Checkbutton(frame,text='将当前人脸加入合并',variable=checked,command=toggle,bg='#222c3d',fg='white',selectcolor='#16796e').pack()
 r=row();compare=push(r,'按住对比',lambda:None);compare.bind('<ButtonPress-1>',compare_start);compare.bind('<ButtonRelease-1>',compare_end);push(r,'取消',root.destroy);push(r,'应用当前',apply);merge=push(r,'合并已选 (0)',lambda:apply(True));merge.config(bg='#16796e');
 canvas.bind('<Button-1>',down);canvas.bind('<B1-Motion>',lambda e:(canvas.delete('box'),canvas.create_rectangle(*start,e.x,e.y,outline='#76e8ce',tags='box')) if manual and start else None);canvas.bind('<ButtonRelease-1>',up);canvas.bind('<Configure>',repaint);root.update_idletasks();preset(0);tip.config(text='正在本机检测人脸…');repaint()
 def ready():
  if not det.done():root.after(25,ready);return
  try:boxes.extend(det.result())
  except Exception:pass
  if manual or src is not None:return
  choose(0) if boxes else mark()
  if sys.argv[-1]=='test':
   assert read_presets(library)=={}
   write_presets(library,{'日常':[presets[1],1]})
   write_presets(library,{'日常':[presets[2],2]})
   refresh_styles();menu.invoke('end')
   assert [v.get() for v in values]==presets[2] and tints.current()==2
   items=read_presets(library);del items['日常'];write_presets(library,items)
   assert not read_presets(library)
   refresh_styles();assert menu.index('end')==0
   print('personal presets save/overwrite/restore/delete PASS')
   assert image_point((155,110),(5,10),(300,200))==(.5,.5)
   checked.set(True);toggle()
   spots.append((.32,.47));preset(2);tints.current(2)
   choose(1);assert not spots and not checked.get();preset(1);checked.set(True);toggle()
   if len(boxes)>2:choose(2);assert not checked.get() and included=={0,1}
   choose(0);assert checked.get() and spots==[(.32,.47)] and tints.current()==2 and [v.get() for v in values]==presets[2]
   choose(1);assert [v.get() for v in values]==presets[1]
   draw();root.after(550,lambda:apply(True))
 root.bind('<Escape>',lambda e:choose(idx) if manual and src is not None else None)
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
   try:
    run();result=cv.imread('result.png');assert result is not None
    left,top=map(int,pathlib.Path('pos.txt').read_text().split(','))
    expected=im.copy()
    for box,params in zip(boxes,[(presets[2],[(.32,.47)],2),(presets[1],[],0)]):
     xx,yy,reg,pt=prepare(im,box);view=expected[yy:yy+reg.shape[0],xx:xx+reg.shape[1]]
     view[:]=edit(view,pt,*params)
    actual=im.copy();actual[top:top+result.shape[0],left:left+result.shape[1]]=result
    assert np.array_equal(actual,expected),'unexpected merged pixels'
    print('per-face state, explicit selection and merged pixels PASS')
   finally:
    os.chdir(prev)
    for f in tmp.iterdir():f.unlink()
    tmp.rmdir()
 else:
  im=cv.imdecode(np.fromfile('input.png',np.uint8),1);run()
