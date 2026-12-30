"""Draws the awards of the RKKF (content/Rkkf/Awards.png, 8x8 cells of 128 px) and writes their XML. Own drawings, no outside art.
Run: python3 tools/awards/draw.py   (needs rsvg-convert and Pillow)"""
import math, subprocess, os, io
from PIL import Image, ImageDraw, ImageFont
HERE=os.path.dirname(os.path.abspath(__file__)); OUT=os.path.join(HERE,'..','..','content','Rkkf')
G,GD,S,SD,R,RD,B,K,W='#f0c04a','#8a5a12','#dfe5ea','#6d7880','#c8202c','#7a0f18','#2b5f9e','#1c1f26','#f7f3e6'
C=64
def pt(r,a,cx=C,cy=C): a=math.radians(a-90); return cx+r*math.cos(a),cy+r*math.sin(a)
def poly(ps,f,s=None,w=2): return '<path d="M'+' L'.join(f'{x:.1f} {y:.1f}' for x,y in ps)+f'Z" fill="{f}"'+(f' stroke="{s}" stroke-width="{w}" stroke-linejoin="round"' if s else '')+'/>'
def star(n,R1,r,f,s=None,w=2,cx=C,cy=C,rot=0): return poly([pt(R1 if i%2==0 else r,rot+i*180/n,cx,cy) for i in range(2*n)],f,s,w)
def circ(r,f,s=None,w=2,cx=C,cy=C): return f'<circle cx="{cx}" cy="{cy}" r="{r}" fill="{f}"'+(f' stroke="{s}" stroke-width="{w}"' if s else '')+'/>'
def line(d,s,w=4,f='none'): return f'<path d="{d}" fill="{f}" stroke="{s}" stroke-width="{w}" stroke-linecap="round" stroke-linejoin="round"/>'
def fill(d,f,s=None,w=2): return f'<path d="{d}" fill="{f}"'+(f' stroke="{s}" stroke-width="{w}" stroke-linejoin="round"' if s else '')+'/>'
def facet(n,R1,r,c1,c2,edge,rot=0,cy=C):
    o=''
    for i in range(n):
        a=rot+i*360/n; h=180/n
        o+=poly([(C,cy),pt(R1,a,C,cy),pt(r,a+h,C,cy)],c1)+poly([(C,cy),pt(R1,a,C,cy),pt(r,a-h,C,cy)],c2)
    return o+star(n,R1,r,'none',edge,2,cy=cy,rot=rot)
def rays(n,R1,r,c,s): return star(n,R1,r,c,s,1.5)
def cross(R1,w1,w2,c,s,rot=0):
    ps=[]
    for i in range(4):
        a=math.radians(rot+90*i); ca,sa=math.cos(a),math.sin(a)
        for x,y in ((-w1,-w1),(-w2,-R1),(w2,-R1),(w1,-w1)): ps.append((C+x*ca-y*sa,C+x*sa+y*ca))
    return poly(ps,c,s,3)
def laurel(c=G,s=GD,r=45,cy=C):
    o=''
    for sd in(1,-1):
        for i in range(8):
            a=180-sd*(12+i*18); x,y=pt(r,a,C,cy)
            o+=f'<ellipse cx="{x:.1f}" cy="{y:.1f}" rx="3.6" ry="8" fill="{c}" stroke="{s}" stroke-width="1.2" transform="rotate({a+(-35 if sd>0 else 35)+90*0:.0f} {x:.1f} {y:.1f})"/>'
    return o
def gear(R1,c,s,n=12):
    return ''.join(f'<rect x="{C-5}" y="{C-R1}" width="10" height="14" rx="2" fill="{c}" stroke="{s}" stroke-width="2" transform="rotate({i*360/n} 64 64)"/>' for i in range(n))+circ(R1-7,c,s)
# ---- emblems, drawn round 64,64 within radius ~22
def heart(c=R,s=RD,k=1.0): return f'<g transform="translate(64 66) scale({k})">'+fill('M0 20 C-30 0 -22 -20 -10 -18 C-4 -17 0 -12 0 -9 C0 -12 4 -17 10 -18 C22 -20 30 0 0 20Z',c,s,2.5)+'</g>'
def plus(r,w,c,s=None,cy=C): return cross_plain(r,w,c,s,cy)
def cross_plain(r,w,c,s,cy): return poly([(C-w,cy-r),(C+w,cy-r),(C+w,cy-w),(C+r,cy-w),(C+r,cy+w),(C+w,cy+w),(C+w,cy+r),(C-w,cy+r),(C-w,cy+w),(C-r,cy+w),(C-r,cy-w),(C-w,cy-w)],c,s,2)
E={}
E['hands']=heart(k=.8)+line('M44 74 C50 86 60 86 64 80 C68 86 78 86 84 74',G,5)+plus(5,2,W,cy=62)
E['hope']=fill('M64 44 C76 56 78 66 64 84 C50 66 52 56 64 44Z','#6fc3e8',S,2)+plus(8,3,R,W)
E['light']=heart(k=.95)+line('M52 62 L60 62 L63 52 L67 74 L70 62 L77 62',W,3)+line('M64 48 C64 40 74 40 74 48',R,5)
E['doctor']=line('M64 42 L64 86',G,4)+line('M56 82 C78 78 48 68 66 63 C82 58 50 54 62 47',S,4)+circ(3.5,S,cx=62,cy=46)+star(5,7,3,R,G,1,cy=41)
E['house']=fill('M42 68 Q64 90 86 68 L80 82 Q64 90 48 82Z',S,K)+''.join(circ(5,G,GD,1.5,cx=x,cy=y)+fill(f'M{x-7} {y+14} Q{x} {y+2} {x+7} {y+14}Z',G,GD,1.5) for x,y in((50,52),(64,46),(78,52)))
E['ark']=fill('M40 66 Q42 54 62 54 L76 54 Q90 58 90 66 Q88 78 70 78 L52 78 Q42 78 40 66Z',S,K)+fill('M58 54 L58 44 L70 44 L72 54Z',S,K)+''.join(circ(3.5,'#6fc3e8',K,1.5,cx=x,cy=66) for x in(54,65,76))
E['duty']=fill('M50 44 L78 44 L78 84 L50 84Z',W,K)+line('M55 53 H73 M55 60 H73 M55 67 H66',SD,2.5)+line('M60 74 L66 80 L80 62','#2f8f4a',5)
E['wheel']=circ(15,'none',G,5)+circ(4,G)+''.join(line(f'M{pt(5,a)[0]:.1f} {pt(5,a)[1]:.1f} L{pt(23,a)[0]:.1f} {pt(23,a)[1]:.1f}',G,3.5) for a in range(0,360,45))
E['shield']=fill('M64 42 L84 49 Q84 74 64 88 Q44 74 44 49Z',B,S,3)+star(5,12,5,G,GD,1.5)
E['claws']=''.join(line(f'M{x+8} 44 Q{x+2} 62 {x-8} 84',W,5) for x in(52,65,78))
E['watch']=fill('M40 64 Q64 40 88 64 Q64 88 40 64Z',W,K)+circ(10,B,K)+circ(4,K)+line('M64 40 V46 M48 44 L51 50 M80 44 L77 50',G,3)
E['wall']=''.join(f'<rect x="{x}" y="{y}" width="14" height="9" fill="{R}" stroke="{W}" stroke-width="1.5"/>' for y,xs in((46,(43,57,71)),(55,(50,64)),(64,(43,57,71)),(73,(50,64))) for x in xs)
E['hull']=fill('M42 48 H86 V80 H42Z',S,K)+line('M64 48 L60 58 L68 66 L62 80',R,4)+''.join(circ(2,SD,cx=x,cy=y) for x in(47,81) for y in(53,64,75))+star(6,9,3,G,cx=65,cy=62)
E['tools']=line('M48 82 L76 52',S,7)+fill('M68 40 L88 52 L82 62 L62 50Z',S,K)+line('M80 84 L56 58',G,7)+line('M48 46 A9 9 0 1 0 60 58',G,6)
E['ore']=poly([(64,50),(80,60),(76,82),(52,82),(48,60)],'#58c08a','#1d5a3c')+line('M64 50 L64 82 M48 60 L64 66 L80 60','#1d5a3c',2)+line('M46 54 Q64 34 82 54',S,5)
E['drop']=fill('M64 42 C76 58 82 66 80 74 C77 90 51 90 48 74 C46 66 52 58 64 42Z','#4aa3df',W)+line('M46 84 L82 48',R,6)
E['atom']=''.join(f'<ellipse cx="64" cy="64" rx="24" ry="9" fill="none" stroke="{G}" stroke-width="3" transform="rotate({a} 64 64)"/>' for a in(0,60,120))+circ(6,R,G)
E['bomb']=''.join(f'<path d="M64 64 L{pt(25,a-28)[0]:.1f} {pt(25,a-28)[1]:.1f} A25 25 0 0 1 {pt(25,a+28)[0]:.1f} {pt(25,a+28)[1]:.1f}Z" fill="{G}"/>' for a in(0,120,240))+circ(9,K)+circ(5,R,G)
E['lamp']=fill('M50 58 A14 14 0 1 1 78 58 C78 68 71 70 71 76 H57 C57 70 50 68 50 58Z','#ffe58a',GD)+line('M58 81 H70 M60 86 H68',S,3)+line('M59 60 L64 66 L69 60',GD,2)
E['spark']=poly([(70,38),(46,68),(61,68),(56,90),(82,58),(67,58)],G,GD)
E['fire']=fill('M64 40 C68 52 84 58 80 74 C77 90 51 90 48 74 C46 62 58 60 64 40Z','#f0742a',RD)+fill('M64 60 C67 68 74 70 71 78 C68 86 59 86 57 78 C56 71 62 70 64 60Z','#ffd95a')
E['anchor']=circ(5,'none',S,4,cy=45)+line('M64 50 V84 M53 58 H75 M44 72 Q46 86 64 86 Q82 86 84 72',S,5)
E['north']=star(4,27,6,W,B,2)+star(4,15,5,G,GD,1,rot=45)
E['globe']=circ(21,'#9fd3ea',B,3)+line('M45 58 Q60 66 82 54 M48 76 Q62 66 84 72 M64 43 Q52 60 62 85',R,2.5)
E['course']=fill('M64 40 L82 86 L64 76 L46 86Z',G,GD,2.5)+line('M64 40 V76',GD,2)
E['hero']=''
E['moloch']=fill('M42 66 Q42 42 64 42 Q86 42 86 66 Q64 74 42 66Z','#b06a9a',K)+line('M48 70 Q44 80 50 88 M58 72 Q56 82 60 90 M70 72 Q74 82 69 90 M80 70 Q86 80 78 88','#b06a9a',4)+circ(4,'#ffe58a',K,1.5,cx=64,cy=57)
E['endworm']=line('M42 84 Q46 58 62 64 Q80 70 76 50','#8d7b5a',13)+fill('M66 50 Q66 34 84 38 L78 46 L90 50 Q84 60 70 58Z','#8d7b5a',K)+circ(2.5,R,cx=74,cy=44)
E['doomworm']=line('M44 46 Q84 44 74 64 Q66 80 46 80','#7b2f3a',12)+''.join(line(f'M{x} {y} l{dx} {dy}',W,2.5) for x,y,dx,dy in((60,40,2,-6),(78,52,7,-2),(74,72,6,4),(58,86,2,5)))+circ(6,K,W,2,cx=46,cy=80)
E['charybdis']=circ(23,'#3b4b63',K)+star(9,20,11,W,K,1)+circ(10,R,K)+circ(4,K)
E['latcher']=fill('M64 38 Q82 50 76 66 H52 Q46 50 64 38Z','#5a7d5a',K)+line('M54 68 Q42 76 48 88 M61 68 Q56 80 60 90 M67 68 Q72 80 68 90 M74 68 Q86 76 80 88','#5a7d5a',4)+line('M64 60 V80',R,3.5)+circ(3,'#ffe58a',cx=58,cy=54)+circ(3,'#ffe58a',cx=70,cy=54)
E['thalamus']=fill('M46 66 Q40 50 54 48 Q60 38 70 45 Q86 44 84 60 Q90 74 76 80 Q68 88 60 81 Q44 84 46 66Z','#d98a8a',RD)+line('M64 46 Q58 58 66 64 Q72 72 64 82 M52 58 Q58 60 56 68 M76 54 Q70 60 77 68',RD,2.5)
E['coalition']=fill('M64 42 L82 49 Q82 72 64 86 Q46 72 46 49Z','#4d6f8f',S,2.5)+line('M66 42 L58 56 L70 64 L60 86',W,4)
E['pirate']=line('M46 84 L82 58 M82 84 L46 58',S,5)+circ(13,W,K,2,cy=56)+circ(3.5,K,cx=59,cy=55)+circ(3.5,K,cx=69,cy=55)+line('M59 65 H69',K,3)
E['husk']=fill('M50 46 Q64 36 78 46 L76 72 Q64 84 52 72Z','#9aa86a',K)+circ(5,K,cx=57,cy=57)+circ(5,K,cx=71,cy=57)+line('M64 68 Q58 78 66 82 Q74 86 68 92','#d8553a',4)
E['hunt1']=fill('M44 50 Q64 40 84 50 L78 60 L73 54 L68 64 L64 54 L60 64 L55 54 L50 60Z',W,K,1.5)+fill('M46 80 Q64 90 82 80 L77 70 L72 77 L67 68 L62 77 L57 69 L52 76Z',W,K,1.5)
E['hunt5']=E['hunt1']+star(5,11,4.5,R,G,1.5,cy=65)
E['abyss']=line('M42 48 Q48 42 53 48 T64 48 T75 48 T86 48','#7fc7e8',4)+line('M64 54 V80 M54 72 L64 84 L74 72',W,5)
E['rescue']=circ(17,'none',W,11)+''.join(line(f'M{pt(12,a)[0]:.1f} {pt(12,a)[1]:.1f} L{pt(22,a)[0]:.1f} {pt(22,a)[1]:.1f}',R,8).replace('round"','butt"',1) for a in(45,135,225,315))
E['phoenix']=fill('M64 84 Q54 74 40 72 Q42 54 48 46 Q52 60 62 62 Q58 50 64 40 Q70 50 66 62 Q76 60 80 46 Q86 54 88 72 Q74 74 64 84Z','#f0742a',RD)+circ(3,G,cx=64,cy=50)
E['veteran']=line('M46 74 L64 60 L82 74 M46 84 L64 70 L82 84 M46 64 L64 50 L82 64',G,5)
E['music']=fill('M42 50 L56 46 V84 L42 80Z',R,K)+fill('M86 50 L72 46 V84 L86 80Z',R,K)+''.join(line(f'M{x} {47+i%2*3} V{83-i%2*3}',S,2.5) for i,x in enumerate((59,63,67,70)))+''.join(circ(1.8,W,cx=48,cy=y) for y in(56,64,72))
E['flora']=line('M64 86 Q58 68 64 46 M62 72 Q50 72 46 60 M63 64 Q76 64 80 52','#58c08a',4)+''.join(circ(5,'#b9e07a','#2d5a2c',1.5,cx=x,cy=y) for x,y in((64,44),(45,58),(81,50)))+line('M44 86 L84 46',R,5)
E['bottle']=fill('M58 42 H70 V54 Q78 60 78 68 V86 H50 V68 Q50 60 58 54Z','#3f8a57',K)+f'<rect x="52" y="68" width="24" height="12" fill="{W}"/>'+line('M58 74 H70',R,3)
E['plank']=''
# ---- the bodies
def order(shape,c1,c2,em,ring=None):
    b={'star5':facet(5,60,27,c1,c2,GD),'star8':rays(24,58,44,G,GD)+facet(8,52,32,c1,c2,GD),'star10':rays(10,60,40,S,SD)+facet(5,54,25,c1,c2,GD),
       'cross':rays(20,50,34,G,GD)+cross(56,12,20,c1,G),'crossx':cross(54,10,17,S,SD,45)+cross(57,12,19,c1,G),
       'sun':rays(32,60,48,G,GD)+circ(44,c1,GD)+laurel(r=44),'gear':gear(56,S,SD)+circ(43,c1,GD),'hex':facet(6,60,46,c1,c2,GD)}[shape]
    return b+circ(30,G,GD)+circ(26,ring or K,c1,2)+em
def medal(stripes,em,metal='g',field=None):
    m,d=(G,GD) if metal=='g' else (S,SD) if metal=='s' else ('#c98a52','#5f3512')
    o='<g>'
    n=sum(w for _,w in stripes); x=34
    clip='<clipPath id="r"><path d="M34 2 H94 V22 L64 42 L34 22Z"/></clipPath>'
    for c,w in stripes: o+=f'<rect x="{x:.1f}" y="0" width="{60*w/n+.4:.1f}" height="44" fill="{c}" clip-path="url(#r)"/>'; x+=60*w/n
    o+='</g>'+line('M34 2 H94 V22 L64 42 L34 22Z',d,2)+circ(5,'none',d,3,cy=43)
    return clip+o+f'<g transform="translate(0 18)">{circ(42*.98,m,d,2.5)}{circ(35,field or K,d,2)}<g transform="translate(64 64) scale(1.22) translate(-64 -64)">{em}</g></g>'
O=order; X=E
A=[ # id, name, drawing
('m_brotherhood','Орден Человечности и Братства',O('star10',R,RD,X['hands'],'#fff6e4')),
('m_hope','Крест Надежды Европы',O('cross','#2f78b7',B,X['hope'],'#0f2742')),
('m_light','Орден Единственного Света',O('star8','#fff0b0','#e8b93c',X['light'],'#2a0d12')),
('m_revolution','Орден Врача Революции',O('sun',R,RD,X['doctor'],'#5a0d14')),
('c_crew','Орден Сбережённого Экипажа',O('star8','#2f8f4a','#1d5a30',X['house'],'#12331d')),
('c_ark','Орден Стального Ковчега',O('hex',S,'#9aa5ad',X['ark'],B)),
('c_duty','Орден Выполненного Долга',O('gear',R,RD,X['duty'],'#3a0c11')),
('c_wheel','Орден Подлёдного Командарма',O('star5',R,RD,X['wheel'],'#10243d')),
('s_shield','Орден Щита Экипажа',O('crossx',B,B,X['shield'],W)),
('s_red','Орден Красной Глубины',O('star5',R,RD,X['claws'],'#3a0c11')),
('s_watch','Орден Ночного Дозора',O('star8','#3a4668','#232c47',X['watch'],'#131a2e')),
('s_wall','Орден Живой Стены',O('hex','#8d99a3','#66727c',X['wall'],K)),
('k_hull','Орден Целого Корпуса',O('gear','#d98b2b',GD,X['hull'],'#2b1c08')),
('k_hands','Орден Золотых Рук',O('star10',G,'#c9932b',X['tools'],'#2b1c08')),
('k_ore','Орден Рудной Жилы',O('hex','#58c08a','#2f7d57',X['ore'],'#0f2a1d')),
('k_dry','Орден Сухих Трюмов',O('star8','#4aa3df',B,X['drop'],'#0f2742')),
('e_atom','Орден Мирного Атома',O('sun','#2b5f9e',B,X['atom'],'#0c1d33')),
('e_lamp','Орден Негаснущего Света',O('star8','#ffd95a','#d99e22',X['lamp'],'#1a2233')),
('e_spark','Орден Золотой Искры',O('gear','#e8b93c',GD,X['spark'],'#22304a')),
('e_fire','Орден Укротителя Огня',O('star5','#e0632a','#97330f',X['fire'],'#2a0f08')),
('n_anchor','Орден Тихой Швартовки',O('crossx','#1f4f86',B,X['anchor'],'#0c1d33')),
('n_star','Орден Полярной Звезды',O('hex','#3c6fb0','#234a80',X['north'],'#0c1836')),
('n_globe','Орден Дальнего Плавания',O('sun','#1f7f8f',B,X['globe'],'#0c2a30')),
('n_course','Орден Верного Курса',O('star10','#1f4f86','#12315a',X['course'],'#0c1d33')),
('hero','Золотая Звезда Героя РККФ',f'<path d="M40 2 H88 V34 H40Z" fill="{R}" stroke="{GD}" stroke-width="2"/>'+line('M44 2 V34 M84 2 V34',G,3)+facet(5,50,21,'#ffe27a','#d79a22',GD,cy=80)+circ(5,G,GD,2,cy=33)),
('x_moloch','Медаль «За победу над Молохом»',medal([(B,2),(W,1),('#b06a9a',3),(W,1),(B,2)],X['moloch'])),
('x_endworm','Медаль «Гибель Червя Рока»',medal([(K,2),(R,1),(K,1),(R,1),(K,2)],X['endworm'],field='#3a0c11')),
('x_doomworm','Медаль «Гибельный червь повержен»',medal([(RD,3),(G,1),(RD,3)],X['doomworm'],field='#141c2b')),
('x_charybdis','Медаль «Глотка Харибды»',medal([(B,1),(R,1),(B,1),(R,1),(B,1)],X['charybdis'],field='#0c1d33')),
('x_latcher','Медаль «Сорванный Блокиратор»',medal([('#2f5f3f',2),(G,1),('#2f5f3f',2)],X['latcher'],'s','#0f2a1d')),
('x_thalamus','Медаль «За выжженный Таламус»',medal([('#d98a8a',2),(K,1),('#d98a8a',2)],X['thalamus'],'s','#2a0f14')),
('x_coalition','Медаль «За разгром солдат Коалиции»',medal([(R,4),(G,1),(R,4)],X['coalition'],field='#3a0c11')),
('x_pirate','Медаль «Гроза пиратов»',medal([(K,1),(W,1),(K,1),(W,1),(K,1)],X['pirate'],'s','#2b2f38')),
('x_husk','Медаль «За борьбу с хасками»',medal([('#9aa86a',2),(RD,1),('#9aa86a',2)],X['husk'],'b','#22260f')),
('x_hunt1','Медаль «Сотня тварей»',medal([(B,3),(S,1),(B,3)],X['hunt1'],'b',RD)),
('x_hunt5','Медаль «Пятьсот тварей»',medal([(B,2),(G,1),(R,1),(G,1),(B,2)],X['hunt5'],'g',RD)),
('x_abyss','Медаль «Вернувшимся из Бездны»',medal([('#0c1836',3),('#4aa3df',1),('#0c1836',3)],X['abyss'],'s','#0c1836')),
('x_baptism','Медаль «Боевое крещение»',medal([('#4aa3df',1),(W,1),('#4aa3df',1)],X['anchor'],'b',B)),
('p_rescue','Медаль «За спасение из моря»',medal([(W,1),('#4aa3df',3),(W,1)],X['rescue'],'s','#1f7f8f')),
('p_phoenix','Медаль «Трижды живой»',medal([('#f0742a',1),(G,1),(R,1)],X['phoenix'],field='#22304a')),
('p_veteran','Медаль «Ветеран Европы»',medal([('#2f8f4a',2),(G,1),('#2f8f4a',2)],X['veteran'],'s','#12331d')),
('p_music','Медаль «Душа экипажа»',medal([(R,1),(W,1),(R,1),(W,1),(R,1)],X['music'],'b','#2b5f9e')),
('p_flora','Медаль «Садовник наоборот»',medal([('#58c08a',2),('#f0742a',1),('#58c08a',2)],X['flora'],'b','#1a1230')),
('p_bottle','Чугунная медаль «За пьянство»',medal([('#555b63',1)],X['bottle'],'b','#2b2f38').replace('#c98a52','#4a4f57')),
('s_nuke','Орден «Военный Атом»',O('star5','#e0b32a','#8a6a10',X['bomb'],K)),
]
P=f'<rect x="8" y="34" width="112" height="60" rx="6" fill="#4a1016" stroke="{G}" stroke-width="4"/>'+''.join(f'<rect x="{16+i%4*24}" y="{42+i//4*16}" width="23" height="13" fill="{c}" stroke="{K}" stroke-width="1"/><rect x="{24+i%4*24}" y="{42+i//4*16}" width="7" height="13" fill="{d}"/>' for i,(c,d) in enumerate(((R,G),(B,W),('#2f8f4a',R),(K,W),(G,R),(W,B),('#4aa3df',K),(R,W),('#9aa86a',RD),(RD,G),(B,R),(W,'#2f8f4a'))))
def render(body,size):
    svg=f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 128 128" width="{size}" height="{size}">{body}</svg>'
    return Image.open(io.BytesIO(subprocess.run(['rsvg-convert','-w',str(size),'-h',str(size)],input=svg.encode(),capture_output=True,check=True).stdout)).convert('RGBA')
if __name__=='__main__':
    cells=A+[('plank','Наградная планка',P)]
    atlas=Image.new('RGBA',(1024,1024))
    for i,(_,_,b) in enumerate(cells): atlas.paste(render(b,124),(i%8*128+2,i//8*128+2))
    atlas.save(os.path.join(OUT,'Awards.png'),optimize=True)
    # the XML: names and words come from the code (Awards.cs), so the two never part
    import re
    code=open(os.path.join(HERE,'..','..','src','NtcsLogistics.Plugin','Awards.cs'),encoding='utf-8').read().replace('HeroId, "','"hero", "').replace('new(Bottle, ','new("p_bottle", ').replace('new(MilitaryAtom, ','new("s_nuke", ')
    defs={m[1]:(m[2],m[3],m[4]) for m in re.finditer(r'new\("(\w+)", "([^"]+)", \w+, (?:\[.*?\]|By\(.*?\)|WithCrew), \d+, "([^"]*)", "([^"]*)"',code)}
    assert set(defs)=={c[0] for c in A}, set(defs)^{c[0] for c in A}
    head='<?xml version="1.0" encoding="utf-8"?>\n<!-- Written by tools/awards/draw.py: do not edit by hand. -->\n'
    items,styles=[],[]
    for i,(id_,_,_) in enumerate(cells):
        rect=f'{i%8*128},{i//8*128},128,128'; tex=f'texture="%ModDir%/Rkkf/Awards.png" sourcerect="{rect}"'
        if id_=='plank':
            items.append(f'''  <Item name="Наградная планка" identifier="ntcs_plank" description="Ордена и медали владельца. Наведи курсор, чтобы рассмотреть каждую награду." category="Misc" tags="smallitem" scale="0.25" impactsoundtag="impact_soft">
    <InventoryIcon {tex} origin="0.5,0.5" />
    <Sprite {tex} depth="0.6" origin="0.5,0.5" />
    <Body width="110" height="60" density="15" />
    <Holdable slots="Any,RightHand,LeftHand" holdpos="30,-15" handle1="0,0" msg="ItemMsgPickUpSelect" />
    <ItemContainer capacity="48" slotsperrow="8" maxstacksize="1" hideitems="true" canbeselected="false">
      <Containable items="ntcsaward" />
    </ItemContainer>
  </Item>'''); continue
        n,f,g=defs[id_]; n=n.replace('"','&quot;'); d=f'За что: {f}.'+(f' Даёт: {g}.' if g else '')
        items.append(f'''  <Item name="{n}" identifier="ntcs_aw_{id_}" description="{d}" category="Misc" tags="smallitem,ntcsaward" scale="0.25" impactsoundtag="impact_soft">
    <InventoryIcon {tex} origin="0.5,0.5" />
    <Sprite {tex} depth="0.6" origin="0.5,0.5" />
    <Body radius="50" density="15" />
    <Holdable slots="Any,RightHand,LeftHand" holdpos="30,-15" handle1="0,0" msg="ItemMsgPickUpSelect" />
  </Item>''')
        styles.append(f'  <ntcs_aw_{id_} color="255,255,255,255" hovercolor="255,255,255,255" selectedcolor="255,255,255,255" pressedcolor="255,255,255,255">\n    <Sprite name="ntcs_aw_{id_}" {tex} tile="false" maintainaspectratio="true" />\n  </ntcs_aw_{id_}>')
    open(os.path.join(OUT,'awards.xml'),'w',encoding='utf-8').write(head+'<Items>\n'+'\n'.join(items)+'\n</Items>\n')
    open(os.path.join(OUT,'awards_style.xml'),'w',encoding='utf-8').write(head+'<Style>\n'+'\n'.join(styles)+'\n</Style>\n')
    # a sheet to look at
    cols=6; cw,ch=250,235; rows=-(-len(cells)//cols); sh=Image.new('RGB',(cols*cw,rows*ch),'#1b2230'); d=ImageDraw.Draw(sh)
    f=ImageFont.truetype('/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf',14)
    for i,(_,n,b) in enumerate(cells):
        x,y=i%cols*cw,i//cols*ch; im=render(b,160); sh.paste(im,(x+45,y+10),im)
        words,ln=n.split(),['']
        for w in words:
            if d.textlength((ln[-1]+' '+w).strip(),font=f)>cw-16: ln.append('')
            ln[-1]=(ln[-1]+' '+w).strip()
        for j,l in enumerate(ln): d.text((x+cw/2,y+184+j*18),l,font=f,fill='#f0e6c8',anchor='mm')
    sh.save('/tmp/awards_sheet.png')
    print(len(cells))
