"""Build-time only Direct3D shader compiler, no compiler required by players."""
import ctypes as C
from pathlib import Path
from ctypes import wintypes as W
from hashlib import sha256
ROOT=Path(__file__).resolve().parents[1]
source=(ROOT/'tools/scene.hlsl').read_bytes()
dll=C.WinDLL('d3dcompiler_47.dll',winmode=0x800)
P=C.c_void_p
compile_shader=dll.D3DCompile
compile_shader.restype=C.c_long
compile_shader.argtypes=[P,C.c_size_t,C.c_char_p,P,P,C.c_char_p,C.c_char_p,W.UINT,W.UINT,C.POINTER(P),C.POINTER(P)]
def dump(blob):
 obj=C.cast(blob,C.POINTER(C.POINTER(P))).contents
 get=lambda k,d:C.WINFUNCTYPE(d,P)(obj[k])(blob)
 try:return C.string_at(get(3,P),get(4,C.c_size_t))
 finally:get(2,W.ULONG)
for tag in ['VS','PS','Resolve','Single']:
 binary=P();error=P()
 hr=compile_shader(source,len(source),b'scene.hlsl',None,None,tag.encode(),b'vs_5_0' if tag=='VS' else b'ps_5_0',(1<<11)|(1<<15),0,C.byref(binary),C.byref(error))
 if error.value:print(dump(error).decode())
 if hr<0:raise ValueError(hr)
 result=dump(binary)
 dest=ROOT/'Review'/('Scene'+tag+'.cso')
 print(tag,len(result),sha256(result).hexdigest())
 dest.write_bytes(result)
