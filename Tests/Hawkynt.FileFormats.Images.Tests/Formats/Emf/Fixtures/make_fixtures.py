"""Writes the metafiles made by hand, each for a group of records, beside this script.

The numbers of the records and the layout of their fields are those of MS-EMF and MS-EMFPLUS.
"""
import os,struct,zlib
OUT=os.path.dirname(os.path.abspath(__file__))
W,H=240,180
def rec(t,d=b''):
    d+=b'\0'*(-len(d)%4); return struct.pack('<2I',t,8+len(d))+d
def emf(name,recs,w=W,h=H):
    body=b''.join(recs); eof=struct.pack('<5I',14,20,0,16,20); n=len(recs)+2; size=108+len(body)+20
    hd=struct.pack('<2I4i4i',1,108,0,0,w-1,h-1,0,0,round(w*2540/96),round(h*2540/96))+struct.pack('<4I2H3I2i2i3I2i',0x464D4520,0x10000,size,n,20,0,0,0,0,9600,9600,2540,2540,0,0,0,2540000,2540000)
    assert len(hd)==108,len(hd); open(f'{OUT}/{name}.emf','wb').write(hd+body+eof)
def p(t,fl=0,d=b''):
    d+=b'\0'*(-len(d)%4); return struct.pack('<2H2I',t,fl,12+len(d),len(d))+d
def plus(*rs): d=b'EMF+'+b''.join(rs); return rec(70,struct.pack('<I',len(d))+d)
V=0xDBC01002
def F(*a): return struct.pack(f'<{len(a)}f',*a)
def I(*a): return struct.pack(f'<{len(a)}I',*[x&0xffffffff for x in a])
def S(*a): return struct.pack(f'<{len(a)}h',*a)
HEAD=p(0x4001,0,I(V,1,96,96))+p(0x4030,2,F(1)); END=p(0x4002)
def only(name,*rs): emf(name,[plus(HEAD,p(0x401E,9),*rs,END)])
def obj(kind,i,d): return p(0x4008,kind<<8|i,d)
def solid(c): return I(V,0,c)
def pen(w,c,flags=0,opt=b'',unit=0,brush=None): return I(V,0,flags,unit)+F(w)+opt+(brush or solid(c))
def path(pts,types,flags=0,raw=None,rle=None):
    return I(V,len(pts),flags)+(raw if raw is not None else b''.join(F(*q) for q in pts))+(rle if rle is not None else bytes(types))
R,G,B,K,Y=0xFFE02020,0xFF20A040,0xFF2040D0,0xFF000000,0xFFF0C020
# shapes
only('Shapes',obj(2,1,pen(3,B)),
 p(0x400E,0x8000,I(R)+F(10,10,60,40)),p(0x400F,0x4001,S(80,10,60,40)),p(0x4010,0x8000,I(G)+F(30,100,150,10,60,40)),
 p(0x4011,1,F(200,120,10,60,60,40)),p(0x4012,1,F(-45,200,80,60,60,40)),p(0x400B,0x4001,I(2)+S(150,60,30,20,190,60,30,40)),
 p(0x4017,1,F(.5)+I(4)+F(20,120,60,110,70,160,15,165)),p(0x4016,0x8000|0x4000,I(Y)+F(.5)+I(4)+S(100,120,140,110,150,160,95,165)),
 p(0x4018,1,F(.5)+I(1,2,4)+F(170,120,185,160,200,120,220,165)),p(0x4019,0x4001,I(4)+S(5,60,5,90,70,90,70,110)))
# compact paths: steps, runs of types, 16 bit
def step(v): return bytes([v&0x7f]) if -64<=v<64 else struct.pack('>H',0x8000|v&0x7fff)
rel=b''.join(step(v) for v in (20,20,80,0,0,60,-80,0)); 
only('CompactPaths',obj(3,1,path([0]*4,[0,1,1,0x81],0x800,raw=rel)),obj(3,2,path([0]*4,[],0x5000,raw=S(120,20,200,20,200,80,120,80),rle=bytes([1,0,2,1,1,0x81]))),
 obj(2,3,pen(4,K)),p(0x4014,0x8001,I(R)),p(0x4015,2,I(3)),
 p(0x400C,0x8800,I(B)+I(4)+b''.join(step(v) for v in (20,100,70,10,-10,50,-60,-5))),p(0x400D,0x2803,I(3)+b''.join(step(v) for v in (120,100,80,10,-30,55))))
# pictures
def png(w,h,rows):
    c=lambda t,d: struct.pack('>I',len(d))+t+d+struct.pack('>I',zlib.crc32(t+d))
    return b'\x89PNG\r\n\x1a\n'+c(b'IHDR',struct.pack('>2I5B',w,h,8,6,0,0,0))+c(b'IDAT',zlib.compress(b''.join(b'\0'+r for r in rows)))+c(b'IEND',b'')
def px(x,y): return (x*30&255,y*40&255,(x+y)%2*200,255 if (x//2+y//2)%2 else 90)
argb=b''.join(bytes((b,g,r,a)) for y in range(6) for x in range(8) for r,g,b,a in [px(x,y)])
pngd=png(8,6,[b''.join(bytes(px(x,y)) for x in range(8)) for y in range(6)])
def bmp(w,h,stride,fmt,kind,d): return I(V,1,w,h,stride,fmt,kind)+d
def cut(i,d,n):
    parts=[d[k:k+n] for k in range(0,len(d),n)]; return b''.join(p(0x4008,0x8500|i if j<len(parts)-1 else 0x8500|i,I(len(d))+q) for j,q in enumerate(parts))
pal=I(0,4)+I(0xFF102030,R,G,Y); idx8=b''.join(bytes([(x+y)%4 for x in range(6)])+b'\0\0' for y in range(6))
rgb24=b''.join(bytes(v for x in range(5) for v in (x*50,y*60,200))+b'\0' for y in range(4))
def di(i,src,dst,fl=0,attr=9): return p(0x401A,fl|i,I(attr,2)+F(*src)+F(*dst))
only('Pictures',obj(5,1,bmp(8,6,32,0x26200A,0,argb)),cut(2,bmp(0,0,0,0,1,pngd),64),obj(5,3,bmp(6,6,8,0x30803,0,pal+idx8)),obj(5,4,bmp(5,4,16,0x21808,0,rgb24)),
 p(0x4021,5),p(0x4022,4),di(1,(0,0,8,6),(10,10,64,48)),di(2,(0,0,8,6),(84,10,64,48)),di(2,(2,1,4,3),(158,10,64,48)),
 p(0x401B,3,I(9,2)+F(0,0,6,6)+I(3)+F(20,80,70,70,30,130)),di(4,(0,0,5,4),(90,80,60,48)),di(3,(-2,-2,10,10),(160,80,60,60)))
only('PictureSmooth',obj(5,1,bmp(5,4,16,0x21808,0,rgb24)),p(0x4021,7),p(0x4022,4),di(1,(0,0,5,4),(20,20,200,140)))
# state
sq=lambda x,y,w,h,c: p(0x400A,0x8000,I(c,1)+F(x,y,w,h))
only('State',sq(0,0,30,30,R),p(0x4025,0,I(0)),p(0x402D,0,F(40,0)),p(0x402E,0,F(2,1)),sq(0,0,15,30,G),p(0x4025,0,I(1)),p(0x402F,0,F(30)),sq(10,10,20,20,B),p(0x4026,0,I(0)),sq(0,40,30,30,Y),
 p(0x4027,2,F(100,40,120,60)+F(0,0,60,30)+I(2)),sq(0,0,60,30,0xFFC0C0C0),sq(5,5,20,20,R),p(0x4029,0,I(2)),
 p(0x4028,0,I(3)),p(0x402D,0,F(0,80)),sq(0,0,30,30,B),p(0x4029,0,I(3)),
 p(0x4030,6,F(1)),sq(12,22,10,10,G),p(0x4030,4,F(.5)),sq(1.4,2.4,.5,.5,R),p(0x4030,3,F(1)),sq(110,90,30,30,K))
# clip areas
def clipd(x,y,mode): return p(0x4031)+p(0x4032,0,F(x,y,40,40))+p(0x4032,mode<<8,F(x+20,y+20,40,40))+sq(x-5,y-5,75,70,B)
region=I(V,4)+I(2)+I(0x10000000)+F(20,150,60,15)+I(5)+I(0x10000000)+F(100,140,20,20)+I(0x10000000)+F(90,130,50,40)
only('Clips',*[clipd(10+(i%3)*75,8+(i//3)*62,m) for i,m in enumerate((0,1,2,3,4,5))],p(0x4031),obj(4,1,region),p(0x4013,0x8001,I(R)),
 p(0x4032,0,F(160,130,30,30)),p(0x4035,0,F(20,10)),sq(150,120,80,60,G))
# brushes
def lin(rect,a,b,flags=0,wrap=0,opt=b''): return I(V,4,flags,wrap)+F(*rect)+I(a,b,a,b)+opt
fr=lambda i,x,y,w,h: p(0x400A,0,I(i,1)+F(x,y,w,h))
only('Brushes',obj(1,1,I(V,1,4,K,0xFFFFE0A0)),fr(1,10,10,60,40),obj(1,2,I(V,1,2,R,0)),fr(2,80,10,60,40),obj(1,3,lin((150,10,80,40),R,B)),fr(3,150,10,80,40),
 obj(1,4,lin((10,60,30,40),R,B,8,1,I(3)+F(0,.25,1)+F(0,1,0))),fr(4,10,60,90,40),obj(1,5,lin((110,60,60,40),R,B,4,0,I(4)+F(0,.3,.6,1)+I(K,G,Y,B))),fr(5,110,60,60,40),
 obj(1,6,I(V,2,2,0)+F(4,0,0,4,10,110)+bmp(5,4,16,0x21808,0,rgb24)),fr(6,10,110,90,60),
 obj(1,7,I(V,3,0,4,0xFFFFFFFF)+F(170,140)+I(1,R)+I(4)+F(110,110,230,110,230,170,110,170)),fr(7,110,110,120,60),obj(1,8,I(V,0,0x80FF0000)),fr(8,60,30,60,100))
# pens
ln=lambda i,*q: p(0x400D,i,I(len(q)//2)+F(*q))
only('Pens',obj(2,1,pen(8,R,0x20,I(1))),ln(1,10,15,230,15),obj(2,2,pen(8,B,0x20|0x40,I(2,2))),ln(2,10,35,230,35),obj(2,3,pen(8,G,0x26,I(2,1,3))),ln(3,14,55,226,55),
 obj(2,4,pen(12,K,0x400,I(4)+F(0,.25,.75,1))),ln(4,10,80,230,80),obj(2,5,pen(10,R,8,I(2))),ln(5,20,140,50,100,80,140),obj(2,6,pen(10,B,8,I(1))),ln(6,90,140,120,100,150,140),
 obj(2,7,pen(10,G,0x200,I(1))),p(0x400B,7,I(1)+F(170,100,50,40)),obj(2,8,pen(1.5,K,unit=6)),ln(8,10,160,110,160),
 obj(2,9,pen(4,R,0x1000,(lambda c:I(len(c))+c)(I(V,1)+F(4,4,0)+I(1,0,0,0)+F(10,1,0,0,0,0)))),ln(9,120,160,220,160),obj(2,10,pen(6,Y,0x180,F(1)+I(4)+F(3,1,1,1))),ln(10,10,172,230,172))
# text
def font(size,style,name,unit=2): return I(V)+F(size)+I(unit,style,0,len(name))+name.encode('utf-16le')
def fmt(fl=0,al=0,la=0,lead=1/6,trail=1/6,tr=1.03,trim=0): return I(V,fl,0,al,la,0,0)+F(0)+I(0)+F(lead,trail,tr)+I(trim,0,0)
def ds(f,c,fm,t,x,y,w,h): return p(0x401C,0x8000|f,I(c,fm,len(t))+F(x,y,w,h)+t.encode('utf-16le'))
only('Text',obj(6,1,font(18,0,'Arial')),obj(6,2,font(16,3,'Times New Roman')),obj(6,3,font(12,4,'Courier New',3)),obj(7,4,fmt()),obj(7,5,fmt(al=1,la=1)),obj(7,6,fmt(al=2,la=2)),
 ds(1,K,4,'Plain text',5,5,230,30),ds(2,R,5,'Centred',5,35,230,30),ds(3,B,6,'Right',5,65,230,30),
 ds(1,K,4,'Some words that must wrap at the edge',5,95,110,80),
 p(0x4036,0x8001,I(G,5,0,5)+'Glyph'.encode('utf-16le')+F(130,120)),p(0x4036,0x8001,I(B,1,0,3)+'ABC'.encode('utf-16le')+F(130,150,155,155,180,160)))
# copying transparency, clearing
only('Copying',p(0x4009,0,I(0xFFE0F0FF)),sq(20,20,100,100,R),p(0x4023,1),sq(60,60,100,100,0x4000FF00),p(0x4023,0),sq(140,20,60,60,0x400000FF),p(0x4032,0,F(170,120,50,50)),p(0x4009,0,I(0)))
# plain records
dib=I(40,8,6)+struct.pack('<2H',1,24)+I(0,0,0,0,0,0); bits=b''.join(b''.join(bytes((x*30,(5-y)*40,220)) for x in range(8)) for y in range(6))
dib32=I(40,8,6)+struct.pack('<2H',1,32)+I(0,0,0,0,0,0); b32=b''.join(bytes((b*a//255,g*a//255,r*a//255,a)) for y in range(5,-1,-1) for x in range(8) for r,g,b,a in [px(x,y)])
mono=I(40,8,8)+struct.pack('<2H',1,1)+I(0,0,0,0,2,0)+I(0,0xFFFFFF); mb=b''.join(bytes([v,0,0,0]) for v in (0xF0,0xF0,0xF0,0xF0,15,15,15,15))
BD=I(0,0,W-1,H-1)
sdi=lambda x,y,w,h,sx=0,sy=0,sw=8,sh=6,rop=0xCC0020: rec(81,BD+I(x,y,sx,sy,sw,sh,80,40,120,len(bits),0,rop,w,h)+dib+bits)
def blt(t,x,y,w,h,rop,d=dib32,b=b32,sx=0,sy=0,sw=8,sh=6):
    off=108 if t!=76 else 100
    return rec(t,BD+I(x,y,w,h,rop,sx,sy)+F(1,0,0,1,0,0)+I(0xFFFFFF,0,off,len(d),off+len(d),len(b))+(I(sw,sh) if t!=76 else b'')+d+b)
pat=lambda x,y,w,h,rop: rec(76,BD+I(x,y,w,h,rop,0,0)+F(1,0,0,1,0,0)+I(0xFFFFFF,0,0,0,0,0))
brush=lambda i,c,st=0,ha=0: rec(39,I(i,st,c,ha)); sel=lambda i: rec(37,I(i)); 
emf('Rasters',[sdi(10,10,64,48),sdi(84,10,40,30,2,1,4,3),rec(80,BD+I(140,10,0,0,8,6,76,40,116,len(bits),0,0,6)+dib+bits),blt(114,160,10,64,48,0x01FF0000),brush(1,0x30A0F0),sel(1),pat(10,70,60,40,0xF00021),pat(80,70,60,40,0x5A0049),
 pat(150,70,60,40,0x550009),pat(30,90,60,40,0x5A0049),sdi(100,120,64,48,rop=0x8800C6),blt(116,170,120,64,48,0x00C83C5A&0xFFFFFF)])
tv=lambda x,y,r,g,b: struct.pack('<2i4H',x,y,r<<8,g<<8,b<<8,0)
rg=lambda *rs: I(32,1,len(rs),16*len(rs),0,0,W,H)+b''.join(I(*r) for r in rs)
emf('Areas',[rec(118,BD+I(2,1,0)+tv(10,10,255,0,0)+tv(100,60,0,0,255)+I(0,1)),rec(118,BD+I(2,1,1)+tv(110,10,255,255,0)+tv(160,60,0,128,0)+I(0,1)),rec(118,BD+I(3,1,2)+tv(170,10,255,0,0)+tv(230,10,0,255,0)+tv(200,60,0,0,255)+I(0,1,2)),
 brush(1,0x2020E0,2,4),sel(1),rec(25,I(0xA0E0FF)),rec(43,I(10,70,70,110)),rec(18,I(1)),rec(43,I(80,70,140,110)),rec(94,I(2,0,32,48,80,32)+mono+mb),sel(2),rec(43,I(150,70,230,110)),
 brush(3,0x208020),rec(71,BD+I(64,3)+rg((10,120,50,140),(30,130,70,170))),rec(72,BD+I(48,3,4,4)+rg((80,120,140,170))),rec(73,BD+I(48)+rg((120,140,180,175))),
 rec(20,I(7)),brush(4,0xFFFF00),sel(4),sel(0x80000008),rec(43,I(190,120,230,170)),rec(20,I(13))])
def txt(x,y,t,dx=None,opt=0,box=(0,0,0,0),mode=2): 
    n=len(t); s=t.encode('utf-16le')+(b'\0\0' if n%2 else b''); return rec(84,BD+I(mode)+F(1,1)+I(x,y,n,76,opt)+I(*box)+I(76+len(s) if dx else 0)+s+(I(*dx) if dx else b''))
def lf(i,h,w=0,esc=0,wt=400,it=0,ul=0,so=0,name='Arial'): 
    return rec(82,I(i,h,w,esc,esc,wt)+bytes([it,ul,so,0,0,0,0,0])+name.encode('utf-16le').ljust(64,b'\0')+b'\0'*228)
def epen(i,style,w,c,ent=()): return rec(95,I(i,0,0,0,0,style,w,0,c,0,len(ent),*ent))
emf('PlainText',[rec(18,I(1)),lf(1,-18),sel(1),txt(10,5,'Top left'),rec(22,I(24)),txt(10,50,'Baseline'),rec(22,I(6)),txt(170,5,'Centre'),rec(22,I(2)),txt(230,30,'Right'),rec(22,I(8)),txt(150,60,'Bottom'),
 rec(22,I(0)),lf(2,-16,0,300,700,1,0,0,'Times New Roman'),sel(2),txt(20,130,'Turned'),lf(3,20,0,0,400,0,1,1),sel(3),txt(110,70,'Lines'),rec(18,I(2)),rec(25,I(0x80FFFF)),txt(110,100,'Behind'),txt(110,130,'S p a',[15,8,20,8,12]),rec(22,I(1)),rec(27,I(20,150)),txt(0,0,'One '),txt(0,0,'two')])
emf('PlainLines',[epen(1,0x10201,6,0x2020E0),sel(1),rec(27,I(10,15)),rec(54,I(230,15)),epen(2,0x10007,4,0xA04020,(12,8)),sel(2),rec(27,I(10,30)),rec(54,I(230,30)),rec(38,I(3,1,1,0,0xFF0000)),sel(3),rec(18,I(1)),rec(27,I(10,45)),rec(54,I(230,45)),
 epen(4,0x12200,8,0x208020),sel(4),sel(0x80000005),rec(4,BD+I(3,20,100,50,60,80,100)),rec(38,I(5,6,8,0,0x808080)),sel(5),rec(43,I(100,60,160,100)),rec(38,I(6,0,1,0,0)),sel(6),rec(45,I(170,60,230,100,230,60,170,60)),rec(47,I(10,115,70,170,70,115,10,115)),rec(46,I(80,115,140,170,140,170,80,130)),
 rec(44,I(150,115,190,170,20,20)),rec(59),rec(27,I(200,120)),rec(54,I(230,120)),rec(54,I(215,165)),rec(61),rec(60),rec(64,BD),rec(17,I(2)),rec(12,I(0,175)),rec(27,I(20,0)),rec(54,I(300,40))])
