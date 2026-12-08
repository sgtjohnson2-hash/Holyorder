"""Tiny orthographic renderer for Vintage Story cuboid shapes (preview only)."""
import json5, numpy as np, math, sys
from PIL import Image

def rotm(ax, deg):
    a=math.radians(deg); c,s=math.cos(a),math.sin(a)
    if ax=='x': return np.array([[1,0,0],[0,c,-s],[0,s,c]])
    if ax=='y': return np.array([[c,0,s],[0,1,0],[-s,0,c]])
    return np.array([[c,-s,0],[s,c,0],[0,0,1]])

def mat4(R=None,t=None):
    M=np.eye(4)
    if R is not None: M[:3,:3]=R
    if t is not None: M[:3,3]=t
    return M

def local(e):
    o=np.array(e.get('rotationOrigin') or [0,0,0],float)
    R=rotm('x',e.get('rotationX',0))@rotm('y',e.get('rotationY',0))@rotm('z',e.get('rotationZ',0))
    return mat4(t=o)@mat4(R)@mat4(t=-o)@mat4(t=np.array(e['from'],float))

def collect(elems, parentM, texs, out, byname, sizes, tw, th):
    for e in elems:
        M=parentM@local(e)
        byname[e['name']]=M
        f=np.array(e['from'],float); t=np.array(e['to'],float); s=t-f
        sx,sy,sz=s
        P=lambda x,y,z:(M@np.array([x,y,z,1]))[:3]
        # corners: top-left, top-right, bottom-right, bottom-left (as seen from outside)
        C={'north':[P(sx,sy,0),P(0,sy,0),P(0,0,0),P(sx,0,0)],
           'south':[P(0,sy,sz),P(sx,sy,sz),P(sx,0,sz),P(0,0,sz)],
           'west':[P(0,sy,0),P(0,sy,sz),P(0,0,sz),P(0,0,0)],
           'east':[P(sx,sy,sz),P(sx,sy,0),P(sx,0,0),P(sx,0,sz)],
           'up':[P(0,sy,0),P(sx,sy,0),P(sx,sy,sz),P(0,sy,sz)],
           'down':[P(0,0,sz),P(sx,0,sz),P(sx,0,0),P(0,0,0)]}
        for fn,fc in (e.get('faces') or {}).items():
            if fc.get('enabled') is False or 'uv' not in fc: continue
            key=fc.get('texture','#x').lstrip('#')
            img=texs.get(key, texs.get('*'))
            if img is None: continue
            w,h=sizes.get(key,(tw,th))
            out.append((np.array(C[fn]),fc['uv'],fc.get('rotation',0),img,w,h))
        collect(e.get('children',[]),M,texs,out,byname,sizes,tw,th)

def load_shape(path): return json5.load(open(path))

def build(body, bodytex, layers):
    """layers: list of (shape, {texkey: PIL image})"""
    quads=[]; byname={}
    collect(body['elements'],np.eye(4),{'*':bodytex},quads,byname,{},body['textureWidth'],body['textureHeight'])
    for shp,texs in layers:
        sizes={k:tuple(v) for k,v in (shp.get('textureSizes') or {}).items()}
        for e in shp['elements']:
            sp=e.get('stepParentName')
            parent=byname.get(sp, np.eye(4)) if sp else np.eye(4)
            collect([e],parent,texs,quads,{},sizes,shp.get('textureWidth',16),shp.get('textureHeight',16))
    return quads

def render(quads, yaw=0, pitch=10, scale=12, size=(360,560), bg=(40,40,46,255), center=None):
    R=rotm('x',pitch)@rotm('y',yaw)
    W,H=size; img=np.zeros((H,W,4),np.uint8); img[:]=bg; zb=np.full((H,W),-1e9)
    allp=np.concatenate([q[0] for q in quads])
    if center is None: center=(allp.max(0)+allp.min(0))/2
    for corners,uv,rot,tex,tw,th in quads:
        arr=np.asarray(tex.convert('RGBA')); ph,pw=arr.shape[:2]
        p=(corners-center)@R.T
        # view along -z: screen x = p.x, y = -p.y, depth = p.z
        sx=p[:,0]*scale+W/2; sy=-p[:,1]*scale+H/2; d=p[:,2]
        u1,v1,u2,v2=uv
        quv=[(u1,v1),(u2,v1),(u2,v2),(u1,v2)]
        k=(rot//90)%4; quv=quv[-k:]+quv[:-k] if k else quv
        quv=np.array(quv,float); quv[:,0]*=pw/tw; quv[:,1]*=ph/th
        for tri in ((0,1,2),(0,2,3)):
            xs=sx[list(tri)]; ys=sy[list(tri)]
            x0,x1=int(max(0,math.floor(xs.min()))),int(min(W-1,math.ceil(xs.max())))
            y0,y1=int(max(0,math.floor(ys.min()))),int(min(H-1,math.ceil(ys.max())))
            if x1<x0 or y1<y0: continue
            den=(ys[1]-ys[2])*(xs[0]-xs[2])+(xs[2]-xs[1])*(ys[0]-ys[2])
            if abs(den)<1e-9: continue
            X,Y=np.meshgrid(np.arange(x0,x1+1)+.5,np.arange(y0,y1+1)+.5)
            a=((ys[1]-ys[2])*(X-xs[2])+(xs[2]-xs[1])*(Y-ys[2]))/den
            b=((ys[2]-ys[0])*(X-xs[2])+(xs[0]-xs[2])*(Y-ys[2]))/den
            c=1-a-b; m=(a>=-1e-6)&(b>=-1e-6)&(c>=-1e-6)
            if not m.any(): continue
            uvs=quv[list(tri)]
            U=a*uvs[0,0]+b*uvs[1,0]+c*uvs[2,0]; V=a*uvs[0,1]+b*uvs[1,1]+c*uvs[2,1]
            Z=a*d[tri[0]]+b*d[tri[1]]+c*d[tri[2]]
            ui=np.clip(np.floor(U).astype(int),0,pw-1); vi=np.clip(np.floor(V).astype(int),0,ph-1)
            col=arr[vi,ui]
            yy,xx=Y.astype(int),X.astype(int)
            ok=m&(col[...,3]>64)&(Z>zb[yy,xx])
            # simple shading by face normal
            n=np.cross(p[1]-p[0],p[3]-p[0]); n=n/ (np.linalg.norm(n)+1e-9)
            shade=0.65+0.35*abs(n[2])+0.1*n[1]
            c3=np.clip(col[...,:3]*shade,0,255)
            img[yy[ok],xx[ok],:3]=c3[ok]; img[yy[ok],xx[ok],3]=255; zb[yy[ok],xx[ok]]=Z[ok]
    return Image.fromarray(img)
