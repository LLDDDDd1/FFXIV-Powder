"""展开 AVFX 的块结构：python tools\\avfx_tree.py <avfx 文件，或含 avfx 的 pmp / zip>"""
import struct, sys, zipfile
sys.stdout.reconfigure(encoding='utf-8')
def valid(b):
    i = 0
    while i < len(b):
        if i + 8 > len(b): return False
        tag, n = b[i:i + 4][::-1].strip(b'\0'), struct.unpack_from('<i', b, i + 4)[0]
        if not tag or not tag.isalnum() or n < 0 or i + 8 + n > len(b): return False
        i += 8 + (n + 3) // 4 * 4
    return len(b) >= 8
def walk(b, depth=0):
    i = 0
    while i < len(b):
        tag, n = b[i:i + 4][::-1].strip(b'\0').decode('latin1'), struct.unpack_from('<i', b, i + 4)[0]; v = b[i + 8:i + 8 + n]
        if valid(v): print('  ' * depth + tag, n); walk(v, depth + 1)
        else: print('  ' * depth + tag, n, (struct.unpack('<i', v)[0], round(struct.unpack('<f', v)[0], 4)) if n == 4 else v[:64].hex())
        i += 8 + (n + 3) // 4 * 4
if zipfile.is_zipfile(sys.argv[1]):
    z = zipfile.ZipFile(sys.argv[1])
    for name in z.namelist():
        if name.endswith('.avfx'): print('==', name); walk(z.read(name))
else: walk(open(sys.argv[1], 'rb').read())
