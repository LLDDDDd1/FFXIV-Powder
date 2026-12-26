"""在原始 gear.zip 上补齐脖子隐藏，生成插件用的模板。
用法：python patch_gear.py <原始 gear.zip> <含 c1501/c1701/c1801 b0002_top.mdl 的目录> <输出 gear.zip>

幽灵套装原版 EQP 没有 HeadHideNeck，各种族独立的脖子连接件 obj/body/b0002 会露出来。
游戏只按 atr_cn_neck 这个名字隐藏连接件，而硌狮族男性、维埃拉族的连接件叫 atr_nek，
所以另外附带三个只改了属性名的模型，几何不变，行为与其他种族一致。
"""
import json, struct, sys, zipfile
OLD, NEW = b'atr_nek\0', b'atr_cn_neck\0'
EQP_HEAD = 0x03C0170000000000  # 原版 0x03C0070000000000 加 HeadHideNeck(1<<44)

def rename(d):
    b = bytearray(d)
    decl = struct.unpack_from('<H', b, 12)[0]
    head = 68 + decl * 136
    size = struct.unpack_from('<I', b, head + 4)[0]
    strings = head + 8
    end = strings + size
    old = b.index(OLD, strings, end) - strings
    # 新名字紧跟最后一个字符串，不能放在补零之后，否则按个数读取的程序会读到空串
    used = len(bytes(b[strings:end]).rstrip(b'\0')) + 1
    table_new = bytes(b[strings:strings + used]) + NEW
    table_new += bytes((size - len(table_new)) % 16)
    add = len(table_new) - size
    meshes, attrs = struct.unpack_from('<HH', b, end + 4)
    submeshes = struct.unpack_from('<H', b, end + 8)[0]
    flags2 = b[end + 27]
    elements = struct.unpack_from('<H', b, end + 24)[0]
    lods = end + 56 + elements * 32
    table = lods + 180 + (120 if flags2 & 0x10 else 0) + meshes * 36
    refs = [table + 4 * i for i in range(attrs) if struct.unpack_from('<I', b, table + 4 * i)[0] == old]
    assert len(refs) == 1 and submeshes
    struct.pack_into('<I', b, refs[0], used)
    def shift(at):
        v = struct.unpack_from('<I', b, at)[0]
        if v: struct.pack_into('<I', b, at, v + add)
    shift(8)                                   # runtime 段大小
    for i in range(3): shift(16 + 4 * i); shift(28 + 4 * i)
    for i in range(3):                         # LOD 内的边缘几何、顶点、索引偏移
        for o in (32, 52, 56): shift(lods + 60 * i + o)
    struct.pack_into('<H', b, head, struct.unpack_from('<H', b, head)[0] + 1)
    struct.pack_into('<I', b, head + 4, size + add)
    b[strings:end] = table_new
    return bytes(b)

if __name__ == '__main__':
    src, models, out = sys.argv[1:]
    with zipfile.ZipFile(src) as z, zipfile.ZipFile(out, 'w', zipfile.ZIP_DEFLATED) as o:
        meta = json.loads(z.read('meta.json'))
        for n in z.namelist():
            if n != 'meta.json': o.writestr(n, z.read(n))
        for r in ('1501', '1701', '1801'):
            name = f'c{r}b0002_top.mdl'
            o.writestr('models/' + name, rename(open(f'{models}/{name}', 'rb').read()))
            meta['DefaultData']['Files'][f'chara/human/c{r}/obj/body/b0002/model/{name}'] = 'models\\' + name
        meta['DefaultData']['Manipulations'].append(
            {'Type': 'Eqp', 'Manipulation': {'SetId': 137, 'Slot': 'Head', 'Entry': EQP_HEAD}})
        o.writestr('meta.json', json.dumps(meta))
