import sys,os; sys.path.insert(0,os.path.expanduser('~/tools'))
from render import *
P=os.path.expanduser('~/vs/pack/')
body=load_shape(P+'vshp/seraph-faceless.json'); bt=Image.open(P+'vshp/seraph-naked.png')
def S(p): return load_shape(P+'shp/seraph/clothing/'+p+'.json')
def T(p): return Image.open(p if p.startswith('/') else P+'tex/seraphclothes/'+p+'.png')
def sheet(layers, out, yaws=(90,-90,45,-135), scale=12, label=None):
    q=build(body,bt,layers)
    ims=[render(q,yaw=y,scale=scale) for y in yaws]
    o=Image.new('RGBA',(sum(i.width for i in ims),ims[0].height))
    x=0
    for i in ims: o.paste(i,(x,0)); x+=i.width
    o.save(out); return o
def L(shape, texs):
    s=shape if isinstance(shape,dict) else S(shape)
    return (s,{k:(T(v) if isinstance(v,str) else v) for k,v in texs.items()})
