import sys,os,json;sys.path.insert(0,os.path.expanduser('~/tools'))
from preview import *
from PIL import ImageDraw, ImageFont
A=os.path.expanduser('~/ashenregalia/assets/ashenregalia/')
P=os.path.expanduser('~/vs/pack/')
arms=json.load(open(A+'config/arms-roll.json'))
def tx(p): return Image.open(A+'textures/'+p+'.png')
font=ImageFont.truetype('/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf',13)
# flat banner cards (texture top+bottom stacked, scaled x4)
cards=[]
for code,label in [(a['code'],a['blazon']) for a in arms]+[('outlaws','Outlaws: Sable, a broken chain Argent'),('rising','Risen serfs: russet, crossed flails Or')]:
    t=tx('block/heraldry/'+code+'-top'); b=tx('block/heraldry/'+code+'-bottom')
    im=Image.new('RGBA',(32,64)); im.paste(t,(0,0)); im.paste(b,(0,32)); im=im.resize((128,256),0)
    c=Image.new('RGBA',(230,300),(40,40,46,255)); c.alpha_composite(im,(51,4))
    d=ImageDraw.Draw(c); words=label.split(' '); line='';y=264;lines=[]
    for w in words:
        if d.textlength(line+' '+w,font=font)>220: lines.append(line); line=w
        else: line=(line+' '+w).strip()
    lines.append(line)
    for i,l in enumerate(lines[:3]): d.text((6,262+i*14),l,fill=(230,225,210),font=font)
    cards.append(c)
cols=10; o=Image.new('RGBA',(230*cols,300*((len(cards)+cols-1)//cols)),(40,40,46,255))
for i,c in enumerate(cards): o.paste(c,((i%cols)*230,(i//cols)*300))
o.save('/tmp/heraldry.png')
# tabards on figures for 8 houses
tiles=[]
for a in arms[:8]:
    q=build(body,bt,[L('upperbodyover/longsleeve-extended',{'uover':tx('entity/tabard/'+a['code'])})])
    t=render(q,yaw=60,pitch=8,scale=11,size=(230,440)); ImageDraw.Draw(t).text((6,6),a['code'],fill=(230,225,210),font=font); tiles.append(t)
o=Image.new('RGBA',(230*8,440)); [o.paste(t,(i*230,0)) for i,t in enumerate(tiles)]; o.save('/tmp/tabards.png')
