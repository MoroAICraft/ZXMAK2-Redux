"""Rebuild the embedded D3D9 shaders. Uses only Python 3 and the system D3D compiler."""
from pathlib import Path
import base64
import ctypes as ct
import os
import re
import sys
import textwrap

tool = Path(__file__).resolve().parent
cs = tool.parents[1] / 'src/ZXMAK2.Host.WinForms/Mdx/Renderers/PixelScaling.cs'
source = (tool / 'PixelScaling.hlsl').read_bytes().replace(b'\r\n', b'\n')
library = ct.WinDLL(str(Path(os.environ['SystemRoot']) / 'System32/d3dcompiler_47.dll'))
compile_shader = library.D3DCompile
ptr = ct.c_void_p
compile_shader.argtypes = [ptr, ct.c_size_t, ct.c_char_p, ptr, ptr, ct.c_char_p, ct.c_char_p,
                           ct.c_uint, ct.c_uint, ct.POINTER(ptr), ct.POINTER(ptr)]
compile_shader.restype = ct.c_long


def call(blob, slot, kind):
    table = ct.cast(blob, ct.POINTER(ct.POINTER(ptr))).contents
    return ct.WINFUNCTYPE(kind, ptr)(table[slot])(blob)


def compile_variant(grid):
    blob, diag = ptr(), ptr()
    data = b'#define GRID %d\n' % grid + source
    try:
        result = compile_shader(data, len(data), None, None, None, b'main', b'ps_3_0',
                                0, 0, ct.byref(blob), ct.byref(diag))
        if diag:
            print(ct.string_at(call(diag, 3, ptr)).decode('ascii'))
        if result < 0:
            raise RuntimeError('D3DCompile failed')
        code = ct.string_at(call(blob, 3, ptr), call(blob, 4, ct.c_size_t))
        print('grid', grid, 'program bytes', len(code))
        return base64.b64encode(code).decode('ascii')
    finally:
        for obj in (diag, blob):
            if obj:
                call(obj, 2, ct.c_ulong)


def format_code(grid):
    encoded = compile_variant(grid)
    return '            Convert.FromBase64String(\n' + ' +\n'.join(
        '                "' + line + '"' for line in textwrap.wrap(encoded, 96)) + '),'


s = cs.read_text(encoding='utf-8-sig')
body = '\n'.join(format_code(grid) for grid in [1, 2, 4])
new, count = re.subn(r'(?<=// BEGIN GENERATED SHADERS\n).*?(?=\n +// END GENERATED SHADERS)', body, s, flags=re.S)
if count != 1:
    raise RuntimeError('missing code markers')
if '--check' in sys.argv:
    if new != s:
        raise RuntimeError('bytecode differs; check HLSL and compiler version')
else:
    cs.write_text(new, encoding='utf-8')
