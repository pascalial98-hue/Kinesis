"""Build the single offline Kinesis asset stream. Requires Python 3 + NumPy only at bake time."""
import gzip, hashlib, lzma, os, struct
from pathlib import Path
import numpy as np

HERE = Path(__file__).resolve().parent
ASSETS = HERE.parent / 'Assets'
TYPES = ('Performance','Paw2','Motion22','Jump51','Direction','Turns25','SideWalk')

class Cursor:
    def __init__(self, data):
        self.data, self.at = data, 0
    def take(self,n):
        start = self.at
        self.at += n
        if self.at>len(self.data): raise ValueError('truncated input')
        return self.data[start:self.at]
    def u(self,n=4):
        return int.from_bytes(self.take(n),'little')
    def token(self):
        return self.take(self.u(1)).decode('ascii')

def clips(c,kind):
    magic = c.take(4)
    if kind=='Motion22':
        for _ in range(c.u(2)):
            c.u(1); c.token(); c.token()
        count = c.u(2)
    elif kind in ('Turns25','Direction'): count = c.u(2)
    elif kind=='Paw2': count = 2 if magic==b'KI02' else 3
    elif kind=='Jump51': count = 24
    elif kind=='SideWalk': count = 2; c.take(4)
    for _ in range(count):
        c.token(); n=c.u(2); c.take(10)
        yield c.at,n,334
        c.take(n*334*4)
        if kind=='Turns25': c.take(n*4)
    if kind=='Direction': c.take(44*12)
    if c.at!=len(c.data): raise ValueError('unknown layout '+kind)

def performance(c, textures, base):
    c.take(4); faces=c.u()
    for _ in range(faces): c.token(); c.token()
    for _ in range(c.u()):
        c.take(5); n=c.u()
        yield c.at,n,faces*7
        c.take(n*faces*28)
    for _ in range(c.u()): c.u(); c.take(c.u())
    for _ in range(c.u()):
        name=c.token(); w=c.u(); h=c.u(); fmt=c.u(1)
        start=c.at
        tex=c.take(5592432 if fmt>4 else w*h*fmt)
        if fmt==4: textures[name]=(base+start,tex)

def swizzle(data):
    return np.frombuffer(data,np.uint8).reshape(-1,4)[:,[2,1,0,3]].tobytes()

def links(c,textures):
    if c.take(4)!=b'KP03': raise ValueError('not KP03')
    for _ in range(c.u()):
        path=c.token(); n=c.u(); digest=c.take(32); start=c.at
        data=c.take(n)
        if hashlib.sha256(data).digest()!=digest: raise ValueError('invalid KP03 file')
        if not path.endswith('.atex'): continue
        for offset,buf in textures.values():
            if len(buf)+80!=len(data): continue
            swap=buf!=data[80:]
            if swap and swizzle(buf)!=data[80:]: continue
            yield start+80,offset,len(buf),int(swap)
            break
    if c.at!=len(c.data): raise ValueError('trailing KP03 data')


def stamp(covered):
    # Git checkout timestamps do not tell whether a bundle needs a rebuild.
    lines=['<Project>', '  <ItemGroup>']
    for path in sorted([*covered,HERE/'pack.py',HERE/'Kinesis.idx',HERE/'Kinesis.lz2']):
        rel=path.relative_to(HERE.parent).as_posix()
        with path.open('rb') as f: digest=hashlib.file_digest(f,'sha256').hexdigest().upper()
        lines.append(f'    <_PackFile Include="$(MSBuildThisFileDirectory)../{rel}" Digest="{digest}"/>')
    lines.extend(['  </ItemGroup>', '</Project>', ''])
    (HERE/'Bundle.props').write_text('\n'.join(lines),encoding='utf-8',newline='\n')

def build():
    encoded=HERE/'Kinesis.lz2.tmp'
    index=HERE/'Kinesis.idx.tmp'
    full=hashlib.sha256()
    items=[]; edits=[]; total=0; covered=set()
    # A single fixed dictionary and properties allow a bounded managed reader.
    filters=[dict(id=lzma.FILTER_LZMA2,preset=8,dict_size=1<<25,lc=3,lp=0,pb=2)]
    def put(path,kit):
        nonlocal total
        kind=path.stem
        key='.'.join(path.relative_to(ASSETS).parts)
        data=path.read_bytes()
        # Original compressed scene envelopes have their own signed-off hashes.
        if path.name!='Scene.gz': data=gzip.decompress(data)
        c=Cursor(data)
        out=bytearray(data)
        if kit and kind in TYPES:
            ranges=performance(c,textures,total) if kind=='Performance' else clips(c,kind)
            for offset,n,width in ranges:
                a=np.frombuffer(data,dtype='<u4',count=n*width,offset=offset).reshape(n,width)
                delta=np.diff(a,axis=0,prepend=np.zeros((1,width),dtype='<u4'))
                planes=delta.T.copy().view(np.uint8).reshape(width,n,4).transpose(2,0,1)
                out[offset:offset+a.nbytes]=planes.tobytes()
                edits.append((0,total+offset,n,width))
        elif path.parent.name=='Share':
            for offset,source,length,swap in links(c,textures):
                out[offset:offset+length]=bytes(length)
                edits.append((1+swap,total+offset,source,length))
        full.update(data)
        items.append((key,len(data),hashlib.sha256(data).digest()))
        total+=len(data)
        dest.write(out)
        covered.add(path)
    with lzma.open(encoded,'wb',format=lzma.FORMAT_RAW,filters=filters) as dest:
        for folder in sorted(ASSETS.iterdir()):
            if folder.name=='Share' or not folder.is_dir(): continue
            textures={}
            for path in sorted(folder.glob('*.gz')): put(path,True)
            put(ASSETS/'Share'/(folder.name+'03.gz'),False)
            for path in sorted((ASSETS/'Share'/'Targets').glob(folder.name+'*.gz')): put(path,False)
            print(folder.name,total,flush=True)
    if covered!=set(ASSETS.rglob('*.gz')): raise ValueError('missing resource')
    with encoded.open('rb') as f: packed=hashlib.file_digest(f,'sha256').digest()
    with index.open('wb') as f:
        f.write(b'KZ01'+packed+full.digest()+struct.pack('<ii',total,len(items)))
        for name,length,digest in items:
            key=name.encode('ascii')
            if len(key)>127: raise ValueError(name)
            f.write(bytes([len(key)])+key+struct.pack('<i',length)+digest)
        f.write(struct.pack('<i',len(edits)))
        for op in edits: f.write(struct.pack('<Biii',*op))
    os.replace(encoded,HERE/'Kinesis.lz2')
    os.replace(index,HERE/'Kinesis.idx')
    stamp(covered)
    print(len(items),'resources,',len(edits),'transforms,',(HERE/'Kinesis.lz2').stat().st_size,'bytes',full.hexdigest())

if __name__=='__main__': build()
