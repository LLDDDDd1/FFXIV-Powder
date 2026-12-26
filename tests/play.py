"""独立模拟播放：python play.py <帧数_每帧毫秒.gif 导出的 pmp> <帧数> <每帧毫秒> <速度>
不复用插件代码。逐游戏帧检查恰好一段可见，且格子中心的颜色对应当时应播放的原图帧。
原图第 i 帧为纯色 (i%16*16, i//16%16*16, i//256*16)。需要 Pillow。"""
import io, json, struct, sys, zipfile
from PIL import Image

def blocks(d):
    i = 0
    while i < len(d):
        n = struct.unpack_from('<i', d, i + 4)[0]
        assert 0 <= n <= len(d) - i - 8, '块长度错误'
        yield d[i:i + 4][::-1].strip(b'\0').decode(), d[i + 8:i + 8 + n]
        i += 8 + ((n + 3) & ~3)
def every(d, t): return [v for k, v in blocks(d) if k == t]
def get(d, *path):
    for t in path: d = every(d, t)[0]
    return d
def num(v): return int.from_bytes(v, 'little')
def curve(d):
    k = get(d, 'Keys'); n = num(get(d, 'KeyC'))
    assert 1 <= n <= 127 and len(k) == n * 16, f'关键帧数 {n}'
    out = [struct.unpack_from('<Hh3f', k, i) for i in range(0, len(k), 16)]
    assert all(a[0] < b[0] for a, b in zip(out, out[1:])) and out[-1][0] < 16383, '关键帧时间'
    return out
def at(c, t): return next((k[4] for k in reversed(c) if k[0] <= t), c[0][4])

def texture(d):
    fmt, w, h, _, mips = struct.unpack_from('<IHHHH', d, 4)
    size = {0x1450: 4, 0x6432: 1}[fmt]; offsets = struct.unpack_from('<13I', d, 28)
    assert w == h and offsets[0] == 80 and len(d) == 80 + sum(size * (w >> l) ** 2 for l in range(mips)), '贴图长度'
    assert all(offsets[l] == 80 + sum(size * (w >> i) ** 2 for i in range(l)) for l in range(mips)), 'mip 偏移'
    out = []
    for l in range(mips):
        n = w >> l; raw = d[offsets[l]:offsets[l] + size * n * n]
        if size == 4: out.append(Image.frombytes('RGBA', (n, n), raw, 'raw', 'BGRA')); continue
        head = struct.pack('<4s7I44x', b'DDS ', 124, 0x81007, n, n, n * n, 0, 1) + struct.pack('<2I4s5I', 32, 4, b'DX10', 0, 0, 0, 0, 0) + struct.pack('<5I', 0x1000, 0, 0, 0, 0)
        out.append(Image.open(io.BytesIO(head + struct.pack('<5I', 98, 3, 0, 1, 0) + raw)).convert('RGBA'))
    return out

def main(pmp, count, delay, speed):
    z = zipfile.ZipFile(pmp); files = json.loads(z.read('meta.json'))['DefaultData']['Files']
    root = get(z.read(files['chara/equipment/e0137/vfx/eff/ve0001.avfx'].replace('\\', '/')), 'AVFX')
    emitter, particles = get(root, 'Emit'), every(root, 'Ptcl')
    paths = [t.rstrip(b'\0').decode() for t in every(root, 'Tex')]; n = len(particles)
    assert n == num(get(root, 'PrCn')) == num(get(emitter, 'PrCn')) == len(paths) == num(get(root, 'TxCn')), '数量字段不一致'
    # 游戏在存活粒子数达到 ClCn 时不再创建，-1 或 0 为不限
    limit = struct.unpack('<i', get(emitter, 'ClCn'))[0]
    assert limit <= 0 or limit >= n, f'粒子上限 {limit}，{n} 段里只有前 {limit} 段会出现'
    items = every(emitter, 'ItPr')
    assert len(items) == n and all([num(x) for x in every(v, 'TgtB')] == list(range(i + 1)) for i, v in enumerate(items)), '发射项'
    end = num(get(root, 'TmLn', 'LpEd'))
    images = [texture(z.read(files[p].replace('\\', '/'))) for p in paths]
    assert sum(f.endswith('.atex') for f in z.namelist()) >= n
    parts = []
    for p in particles:
        uv = get(p, 'UvSt')
        parts.append((curve(get(p, 'Col', 'A')), curve(get(uv, 'Scr', 'X')), curve(get(uv, 'Scr', 'Y')), curve(get(uv, 'Scl', 'X'))[0][4], images[num(get(p, 'TC1', 'TLst'))]))
        assert struct.unpack('<f', get(p, 'Life', 'Val'))[0] == end
    # 应播放的帧：开始时间四舍五入到游戏帧，同一游戏帧保留先到的
    shown = {}; tick = delay * .03 / speed; cycle = count * tick
    start = 0.0  # 逐帧累加而不是相乘，正好落在 .5 时浮点误差才与插件一致
    for i in range(count * max(1, round(end / cycle))):
        shown.setdefault(int(start) + (start % 1 >= .5), i % count); start += delay * .03 / speed
    now = worst = 0
    for t in range(end):
        now = shown.get(t, now); live = [p for p in parts if at(p[0], t) > 0]
        assert len(live) == 1, f'第 {t} 游戏帧有 {len(live)} 段可见'
        _, x, y, scale, levels = live[0]
        for im in levels[:-1] or levels:
            u, v = at(x, t) + .5, at(y, t) + .5
            assert 0 <= u - scale / 2 and u + scale / 2 <= 1 and 0 <= v - scale / 2 and v + scale / 2 <= 1
            c = im.getpixel((int(u * im.width), int(v * im.height)))
            want = (now % 16 * 16, now // 16 % 16 * 16, now // 256 * 16, 255)
            miss = max(abs(a - b) for a, b in zip(c, want)); worst = max(worst, miss)
            assert miss <= 3, f'第 {t} 游戏帧应为原图第 {now} 帧 {want}，实际 {c}'
    print(f'  通过  {count} 帧 × {delay} 毫秒 @ {speed}×：{n} 段，{end} 游戏帧逐帧一致，显示 {len([k for k in shown if k < end])} 帧，颜色误差 ≤{worst}')
if __name__ == '__main__': main(sys.argv[1], int(sys.argv[2]), int(sys.argv[3]), float(sys.argv[4]))
