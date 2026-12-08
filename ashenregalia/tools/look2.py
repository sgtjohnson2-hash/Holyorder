import sys,os;sys.path.insert(0,os.path.expanduser('~/tools'))
from preview import *
from PIL import ImageDraw, ImageFont
A=os.path.expanduser('~/ashenregalia/assets/ashenregalia/')
def tx(p): return Image.open(A+'textures/'+p+'.png')
qs=load_shape(A+'shapes/entity/quiver.json')

cloak=L('shoulder/cape-hood',{'shouldertexture':tx('entity/ranger/cloak')})
jerk=L('upperbodyover/shortsleeve',{'uover':tx('entity/ranger/jerkin')})
quiv=(qs,{'quiver':tx('entity/ranger/quiver')})
font=ImageFont.truetype('/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf',22)
tiles=[]
for name,layers in [('Ranger: jerkin and quiver',[jerk,quiv]),('Ranger: full kit with cloak',[jerk,quiv,cloak])]:
    q=build(body,bt,layers)
    t=Image.new('RGBA',(900,570),(40,40,46,255))
    for i,y in enumerate((60,-120,150)): t.paste(render(q,yaw=y,pitch=8,scale=13,size=(300,520)),(i*300,40))
    ImageDraw.Draw(t).text((20,10),name+'  (front / back / side)',fill=(235,230,215),font=font); tiles.append(t)
o=Image.new('RGBA',(1800,570)); o.paste(tiles[0],(0,0)); o.paste(tiles[1],(900,0)); o.save('/tmp/rangers.png')
o.resize((900,285)).save('/tmp/rangers-small.png')
