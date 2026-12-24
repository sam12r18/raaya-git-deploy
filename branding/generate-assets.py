import io, re
from PIL import Image, ImageDraw
from xml.etree import ElementTree as ET

def render(svg, size):
    root=ET.fromstring(svg)
    q=size*4/108
    im=Image.new("RGBA",(size*4,size*4))
    dr=ImageDraw.Draw(im)
    n=lambda v: round(float(v)*q)
    def xy(x,y):return n(x),n(y)
    def circle(x,y,r,fill):
        dr.ellipse((n(x-r),n(y-r),n(x+r),n(y+r)),fill=fill)
    def path(d,color,width):
        for part in re.findall(r'M[^M]+',d):
            toks=re.findall(r'[MLV]|-?\d+(?:\.\d+)?',part)
            pts=[]; i=0
            while i<len(toks):
                cmd=toks[i];i+=1
                if cmd in ('M','L'):
                    pts.append((float(toks[i]),float(toks[i+1])));i+=2
                elif cmd=='V':
                    pts.append((pts[-1][0],float(toks[i])));i+=1
                else: raise ValueError(cmd)
            dr.line([xy(x,y) for x,y in pts],fill=color,width=n(width),joint='curve')
            for x,y in pts:circle(x,y,width/2,color)
    for el in root:
        kind=el.tag.split('}')[-1]
        if kind=='rect':
            x,y,w,h=[float(el.attrib[k]) for k in ('x','y','width','height')]
            dr.rounded_rectangle((n(x),n(y),n(x+w),n(y+h)),radius=n(el.attrib['rx']),fill=el.attrib['fill'])
        elif kind=='g':
            for e in el:path(e.attrib['d'],el.attrib['stroke'],float(el.attrib['stroke-width']))
        elif kind=='circle':
            circle(*[float(el.attrib[k]) for k in ('cx','cy','r')],el.attrib['fill'])
        else: raise ValueError(kind)
    return im.resize((size,size),Image.Resampling.LANCZOS)
def assets(svg):
    im=render(svg,512)
    data={}
    for size in (96,256):
        out=io.BytesIO();render(svg,size).save(out,format='PNG');data[f'{size}.png']=out.getvalue()
    out=io.BytesIO();im.save(out,format='ICO',sizes=[(16,16),(24,24),(32,32),(48,48),(64,64),(128,128),(256,256)])
    data['icon.ico']=out.getvalue()
    return data

def vector_assets(svg):
    root=ET.fromstring(svg)
    rect,group,*circles=list(root)
    a=rect.attrib
    x,y,w,h,r=map(int,(a['x'],a['y'],a['width'],a['height'],a['rx']))
    background=f'M{x+r},{y} H{x+w-r} A{r},{r} 0 0,1 {x+w},{y+r} V{y+h-r} A{r},{r} 0 0,1 {x+w-r},{y+h} H{x+r} A{r},{r} 0 0,1 {x},{y+h-r} V{y+r} A{r},{r} 0 0,1 {x+r},{y} Z'
    strokes=' '.join(e.attrib['d'] for e in group)
    nodes=[]
    for node in circles:
        cx,cy,r=map(int,(node.attrib['cx'],node.attrib['cy'],node.attrib['r']))
        nodes.append(f'M{cx-r},{cy} A{r},{r} 0 1,0 {cx+r},{cy} A{r},{r} 0 1,0 {cx-r},{cy} Z')
    def vector(mode):
        lines=['<?xml version="1.0" encoding="utf-8"?>',
               '<!-- Generated from branding/raaya-git-deploy.svg. Do not edit by hand. -->',
               '<vector xmlns:android="http://schemas.android.com/apk/res/android"',
               '    android:width="108dp" android:height="108dp" android:viewportWidth="108" android:viewportHeight="108">']
        if mode=='full':lines.append(f'    <path android:fillColor="{a["fill"]}" android:pathData="{background}"/>')
        lines.append(f'    <path android:strokeColor="{group.attrib["stroke"]}" android:strokeWidth="{group.attrib["stroke-width"]}" android:strokeLineCap="round" android:strokeLineJoin="round" android:pathData="{strokes}"/>')
        lines.append(f'    <path android:fillColor="{group.attrib["stroke"] if mode=="mono" else circles[0].attrib["fill"]}" android:pathData="{" ".join(nodes)}"/>')
        return '\n'.join(lines+['</vector>',''])
    def adaptive(mono):
        lines=['<?xml version="1.0" encoding="utf-8"?>','<!-- Generated from branding/raaya-git-deploy.svg. -->','<adaptive-icon xmlns:android="http://schemas.android.com/apk/res/android">',
               '    <background android:drawable="@color/brand_background"/>','    <foreground android:drawable="@drawable/brand_foreground"/>']
        if mono:lines.append('    <monochrome android:drawable="@drawable/brand_monochrome"/>')
        return '\n'.join(lines+['</adaptive-icon>',''])
    return {
        'drawable/brand_mark.xml': vector('full'),
        'drawable/brand_foreground.xml': vector('foreground'),
        'drawable/brand_monochrome.xml': vector('mono'),
        'mipmap-anydpi/ic_launcher.xml': vector('full'),
        'mipmap-anydpi-v26/ic_launcher.xml': adaptive(False),
        'mipmap-anydpi-v33/ic_launcher.xml': adaptive(True),
        'values/brand_colors.xml': f'<?xml version="1.0" encoding="utf-8"?>\n<resources>\n    <color name="brand_background">{a["fill"]}</color>\n</resources>\n',
    }

def repository_assets(svg):
    raster=assets(svg)
    outputs={
        'src/RaayaGitDeploy.App/Assets/Brand/mark.png': raster['96.png'],
        'branding/raaya-git-deploy.png': raster['256.png'],
        'src/RaayaGitDeploy.App/Assets/Brand/RaayaGitDeploy.ico': raster['icon.ico']
    }
    for path, data in vector_assets(svg).items():
        outputs['src/RaayaGitDeploy.Android/Resources/'+path]=data.encode('utf-8')
    return outputs

if __name__ == '__main__':
    from pathlib import Path
    import argparse
    parser=argparse.ArgumentParser(description='Regenerate Raaya Git Deploy native brand assets from its SVG.')
    parser.add_argument('--check', action='store_true',help='Check checked-in asset bytes without changing anything.')
    args=parser.parse_args()
    base=Path(__file__).resolve().parents[1]
    stale=[]
    for path, data in repository_assets((base/'branding/raaya-git-deploy.svg').read_text(encoding='utf-8')).items():
        file=base/path
        if args.check:
            if not file.exists() or file.read_bytes()!=data:stale.append(path)
        else:
            file.parent.mkdir(parents=True,exist_ok=True)
            file.write_bytes(data)
    if stale:
        raise SystemExit('Brand assets need regeneration:\n'+'\n'.join(stale))
    print('Brand assets are consistent.' if args.check else 'Brand assets generated.')
