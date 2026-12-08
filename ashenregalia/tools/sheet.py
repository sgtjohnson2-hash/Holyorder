import sys,os;sys.path.insert(0,os.path.expanduser('~/tools'))
from preview import *
from PIL import ImageDraw, ImageFont
A=os.path.expanduser('~/ashenregalia/assets/ashenregalia/')
ms=load_shape(A+'shapes/entity/mantle.json')
def tx(p): return Image.open(A+'textures/'+p+'.png')
def sur(r): return L('upperbodyover/longsleeve-extended',{'uover':tx('entity/surcoat/'+r)})
def man(r): return (ms,{'mantle':tx('entity/mantle/'+r)})
def coif(c): return L('head/embroidered-coif',{'hat':tx('entity/coif/'+c)})
def robe(): return L('upperbodyover/longsleeve-extended',{'uover':tx('entity/robe/chaplain')})
rows=[('Knight',[sur('knight'),man('knight')]),('Noble',[sur('noble'),man('noble')]),('Grand Master',[sur('noble'),man('grandmaster')]),
 ('Sergeant',[sur('sergeant'),man('sergeant')]),('Man-at-arms',[sur('manatarms')]),('Squire',[sur('squire')]),('Chaplain',[robe(),coif('white')])]
try: font=ImageFont.truetype('/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf',22)
except: font=ImageFont.load_default()
tiles=[]
for name,layers in rows:
    q=build(body,bt,layers)
    a=render(q,yaw=60,pitch=8,scale=13,size=(300,520)); b=render(q,yaw=-120,pitch=8,scale=13,size=(300,520))
    t=Image.new('RGBA',(600,570),(40,40,46,255)); t.paste(a,(0,40)); t.paste(b,(300,40))
    ImageDraw.Draw(t).text((20,10),name+'  (front / back)',fill=(235,230,215),font=font)
    tiles.append(t)
cols=4; W=600*cols; H=570*((len(tiles)+cols-1)//cols)
o=Image.new('RGBA',(W,H),(40,40,46,255))
for i,t in enumerate(tiles): o.paste(t,((i%cols)*600,(i//cols)*570))
o.save('/tmp/uniforms.png')
# banners
def solid(c): return Image.new('RGBA',(16,16),c+(255,))
P=os.path.expanduser('~/vs/pack/')
base={'lead':solid((90,90,95)),'aged':solid((95,75,55)),'oak2':solid((150,120,85)),'white':tx('block/banner/plain-white'),'red':tx('block/banner/plain-red')}
acc={'beauseant':('red','white','black'),'cross':('red','white','red'),'sun':('black','red','black'),'ranger':('green','brown','green')}
bt2=[]
for d in ('beauseant','cross','sun','ranger'):
    for kind in ('ground','wall'):
        shp=load_shape(P+'shp/bannershape/'+kind+'.json')
        t=dict(base); t['symboltop']=tx('block/banner/'+d+'-top'); t['symbolbot']=tx('block/banner/'+d+'-bottom')
        for i,a in enumerate(acc[d],1): t['pennon%d'%i]=tx('block/banner/plain-'+a)
        t['fringes']=tx('block/banner/plain-'+acc[d][0])
        quads=[]; collect(shp['elements'],np.eye(4),t,quads,{},{},16,16)
        im=render(quads,yaw=-20 if kind=='ground' else 0,pitch=5,scale=9 if kind=='ground' else 11,size=(360,500))
        ImageDraw.Draw(im).text((14,10),d+' / '+kind,fill=(235,230,215),font=font)
        bt2.append(im)
o=Image.new('RGBA',(360*8,500),(40,40,46,255))
for i,t in enumerate(bt2): o.paste(t,(i*360,0))
o.save('/tmp/banners.png')
