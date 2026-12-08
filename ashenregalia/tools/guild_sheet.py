import sys,os;sys.path.insert(0,os.path.expanduser('~/tools'))
from preview import *
from PIL import ImageDraw, ImageFont
A=os.path.expanduser('~/ashenregalia/assets/ashenregalia/')
def tx(p): return Image.open(A+'textures/'+p+'.png')
font=ImageFont.truetype('/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf',14)
def card(folder,code,label):
    im=Image.new('RGBA',(32,64)); im.paste(tx(f'block/{folder}/{code}-top'),(0,0)); im.paste(tx(f'block/{folder}/{code}-bottom'),(0,32))
    c=Image.new('RGBA',(170,300),(40,40,46,255)); c.alpha_composite(im.resize((128,256),0),(21,4)); ImageDraw.Draw(c).text((6,270),label,fill=(230,225,210),font=font); return c
cards=[card('guild',k,k) for k in ('council','light','shadow')]
for k in ['blank','bloodfang','skulltusk','blackmaw','ironhand','roteye','boneaxe','redjaw','brokenclaw','gutskin','ashteeth']: cards.append(card('ork',k,k))
o=Image.new('RGBA',(170*7,300*2),(40,40,46,255))
for i,c in enumerate(cards): o.paste(c,((i%7)*170,(i//7)*300))
o.save('/tmp/guilds.png')
tiles=[]
for k in ('council','light','shadow'):
    q=build(body,bt,[L('upperbodyover/longsleeve-extended',{'uover':tx('entity/mage/robe-'+k)}),L('shoulder/cape-hood',{'shouldertexture':tx('entity/mage/cowl-'+k)})])
    for y in (60,-120): tiles.append(render(q,yaw=y,pitch=8,scale=11,size=(230,440)))
o=Image.new('RGBA',(230*6,440)); [o.paste(t,(i*230,0)) for i,t in enumerate(tiles)]; o.save('/tmp/mages.png')
