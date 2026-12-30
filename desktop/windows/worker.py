"""Local image worker. The parent supplies a private per-operation folder."""
import os, sys, pathlib, json
import numpy as np
import cv2 as cv
import onnxruntime as ort

ort.disable_telemetry_events()
cv.setNumThreads(3)
ROOT = pathlib.Path(sys.executable if getattr(sys,'frozen',False) else __file__).resolve().parent
MODELS = pathlib.Path(os.getenv('NEWPHOTO_MODELS', ROOT/'models'))

def session(name, gpu):
    opts = ort.SessionOptions()
    opts.intra_op_num_threads = 4
    opts.enable_mem_pattern = False
    opts.execution_mode = ort.ExecutionMode.ORT_SEQUENTIAL
    providers = ['CPUExecutionProvider']
    if gpu and 'DmlExecutionProvider' in ort.get_available_providers():
        providers.insert(0,'DmlExecutionProvider')
    return ort.InferenceSession(str(MODELS/(name+'.onnx')),opts,providers=providers)

def predict(name, x, gpu):
    try:
        net=session(name,gpu)
        output=net.run(None,{net.get_inputs()[0].name:x})[0]
        if not np.isfinite(output).all(): raise ValueError('invalid model output')
        print(name,net.get_providers()[0],flush=True)
        return output
    except Exception:
        if not gpu: raise
        return predict(name,x,False)

def matting(img, gpu):
    h,w=img.shape[:2]
    x=cv.resize(img,(320,320))[:,:,::-1].astype('f')/255
    x=(x-np.float32([.485,.456,.406]))/np.float32([.229,.224,.225])
    m=predict('u2netp',np.ascontiguousarray(x.transpose(2,0,1)[None]),gpu).squeeze()
    if np.ptp(m)<.05:raise ValueError('未检测到清晰的主体')
    return cv.resize((m-m.min())/np.ptp(m),(w,h)).clip(0,1)

def cover(image,w,h,center):
    ih,iw=image.shape[:2];s=max(w/iw,h/ih)
    x=np.clip(center[0]*s-w*.5,0,max(0,iw*s-w));y=np.clip(center[1]*s-h*.4,0,max(0,ih*s-h))
    return cv.warpAffine(image,np.float32([[s,0,-x],[0,s,-y]]),(w,h),borderMode=cv.BORDER_REPLICATE)

def restore(img,gpu,strength):
    from portrait_local import detect,points
    boxes=detect(img)
    if not boxes:raise ValueError('未检测到正脸，请先裁剪或选择清晰的正面照片')
    p=points(img,boxes[0])
    target=np.float32([[192,240],[321,240],[257,314],[202,371],[313,371]])
    matrix,_=cv.estimateAffinePartial2D(p[[34,88,86,52,61]],target,method=cv.LMEDS)
    if matrix is None:raise ValueError('人脸定位失败')
    face=cv.warpAffine(img,matrix,(512,512),borderMode=cv.BORDER_REFLECT)
    x=cv.dnn.blobFromImage(face,1/127.5,(512,512),(127.5,)*3,swapRB=True)
    y=predict('gfpgan_1.4',x,gpu)[0].transpose(1,2,0)[:,:,::-1]
    restored=np.clip((y+1)*127.5,0,255).astype('uint8')
    mask=np.zeros((512,512),'f');cv.ellipse(mask,(256,259),(175,220),0,0,360,strength,-1)
    mask=cv.GaussianBlur(mask,(0,0),17)
    inv=cv.invertAffineTransform(matrix);size=img.shape[1::-1]
    out=cv.warpAffine(restored,inv,size);blend=cv.warpAffine(mask,inv,size)[:,:,None]
    return np.rint(out*blend+img*(1-blend)).astype('uint8')

def main():
    cfg=json.loads(pathlib.Path('job.json').read_text(encoding='utf-8-sig'))
    img=cv.imread('input.png',cv.IMREAD_UNCHANGED)
    alpha=img[:,:,3] if img.shape[2]==4 else None
    img=img[:,:,:3].copy();gpu=cfg['gpu'];mode=cfg['mode']
    if mode=='restore':
        result=restore(img,gpu,cfg['strength']/100)
        if alpha is not None: result=np.dstack((result,alpha))
    else:
        a=matting(img,gpu)
        if alpha is not None:a*=alpha/255
        if mode=='cut':result=np.dstack((img,np.rint(a*255).astype('uint8')))
        else:
            h,w=img.shape[:2]
            if cfg['width']:
                from portrait_local import detect
                faces=detect(img);center=(w/2,h*.4)
                if faces:
                    x,y,b,c=faces[0];center=(x+b/2,y+c/2)
                w,h=cfg['width'],cfg['height'];img=cover(img,w,h,center);a=cover(a,w,h,center)
            bg=np.array(cfg['color'][::-1],'f')
            if mode=='photo':
                bg=cv.imread('background.png');bh,bw=bg.shape[:2];bg=cover(bg,w,h,(bw/2,bh*.4))
            result=np.rint(a[:,:,None]*img+(1-a[:,:,None])*bg).clip(0,255).astype('uint8')
    if not cv.imwrite('result.png',result):raise IOError('无法保存处理结果')

if __name__=='__main__':
    os.environ['NEWPHOTO_LANDMARK_MODEL']=str(MODELS/'2d106det.onnx')
    try:
        if 'portrait' in sys.argv:
            import runpy
            runpy.run_module('portrait_local',run_name='__main__')
        else:main()
    except Exception as error:
        pathlib.Path('error.txt').write_text(str(error)[:450],encoding='utf8');raise
