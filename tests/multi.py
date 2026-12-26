"""多图核对：python multi.py <pmp> <帧数*毫秒*速度*大小*高度*左右*宽*高>...
不复用插件代码。按游戏的读法从调度、时间线、发射器、粒子、模型一路解析，逐帧核对每张图的画面、循环和位置。
素材颜色约定见 play.py。"""
import json, struct, sys, zipfile
from play import blocks, every, get, num, curve, at, texture
I = lambda v: struct.unpack('<i', v)[0]
def rows(item, first):
    out = []
    for k, v in blocks(item):
        if k == first: out.append({})
        out[-1][k] = I(v) if len(v) == 4 else v
    return out

def main(pmp, wants, sound=False):
    z = zipfile.ZipFile(pmp); files = json.loads(z.read('meta.json'))['DefaultData']['Files']
    root = get(z.read(files['chara/equipment/e0137/vfx/eff/ve0001.avfx'].replace('\\', '/')), 'AVFX')
    lists = {t: every(root, t) for t in ('Schd', 'TmLn', 'Emit', 'Ptcl', 'Tex', 'Modl', 'Bind')}
    for t, c in dict(Schd='ScCn', TmLn='TlCn', Emit='EmCn', Ptcl='PrCn', Tex='TxCn', Modl='MdCn', Bind='BdCn').items():
        assert len(lists[t]) == num(get(root, c)), '数量字段 ' + c
    # 同类块必须连续，顺序与原版相同
    order = [k for i, (k, _) in enumerate(blocks(root)) if k in lists]
    assert [k for i, k in enumerate(order) if i == 0 or order[i - 1] != k] == ['Schd', 'TmLn', 'Emit', 'Ptcl', 'Bind', 'Tex', 'Modl'], order
    sch = lists['Schd'][0]; items = every(sch, 'Item')
    assert len(items) == num(get(sch, 'ItCn')) == len(wants) + int(sound) and all(len(rows(v, 'bEna')) == i + 1 for i, v in enumerate(items)), '调度项'
    started = rows(items[-1], 'bEna'); assert all(r['bEna'] == 1 and r['StTm'] == 0 for r in started)
    lines = [r['TlNo'] for r in started]; assert len(set(lines)) == len(wants) + int(sound) and 1 not in lines, lines
    triggers = every(sch, 'Trgr')
    assert len(triggers) == 12
    for n, t in enumerate(triggers):
        combined = rows(t, 'bEna')
        assert combined[:len(started)] == started
        assert [r['TlNo'] for r in combined[len(started):]] == [1] + [-1] * n, '触发器被改动'
    images = {p: texture(z.read(files[p.rstrip(b'\0').decode()].replace('\\', '/'))) for p in lists['Tex']}
    assert len(images) == len(lists['Tex']) and len(files) >= len(images), '贴图重复'
    seen, planes = set(), []
    for line, (count, delay, speed, size, height, x, w, h) in zip(lines, wants):
        tl = lists['TmLn'][line]; end = I(get(tl, 'LpEd')); assert I(get(tl, 'LpSt')) == 0 and I(get(tl, 'TICn')) == 1
        row, = rows(every(tl, 'Item')[-1], 'bEna'); assert row['bEna'] == 1 and row['StTm'] == 0 and row['EdTm'] == end
        assert I(get(tl, 'BnNo')) == 1 and row['BdNo'] == 1
        em = lists['Emit'][row['EmNo']]; spawn = rows(every(em, 'ItPr')[-1], 'bEnb')
        assert len(every(em, 'ItPr')) == len(spawn) == I(get(em, 'PrCn')) <= I(get(em, 'ClCn')) and struct.unpack('<f', get(em, 'Life', 'Val'))[0] == end
        parts = []
        for r in spawn:
            assert r['TgtB'] not in seen, '粒子被重复使用'; seen.add(r['TgtB'])
            p = lists['Ptcl'][r['TgtB']]; uv = get(p, 'UvSt'); tex = num(get(p, 'TC1', 'TLst')); model = lists['Modl'][num(get(p, 'Data', 'MdNo'))]
            assert struct.unpack('<f', get(p, 'Life', 'Val'))[0] == end and num(get(p, 'RBDT')) == 6
            v = get(model, 'VDrw'); pts = [struct.unpack_from('<2e', v, i) for i in range(0, len(v), 36)]; tc = [struct.unpack_from('<2e', v, i + 20) for i in range(0, len(v), 36)]
            sx, sy = (curve(get(p, 'Scl', a))[0][4] for a in 'XY'); base = curve(get(p, 'Pos', 'Y'))[0][4]
            box = [min(a[0] for a in pts) * sx, max(a[0] for a in pts) * sx, base + min(a[1] for a in pts) * sy, base + max(a[1] for a in pts) * sy]
            for got, want in zip(box, (x - size, x + size, height - size, height + size)): assert abs(got - want) < .005, (box, x, height, size)
            assert all((a[0] * sx > x) == (t[0] > 0) and (base + a[1] * sy > height) == (t[1] < 0) for a, t in zip(pts, tc)), '画面方向'
            planes.append(base)
            parts.append((curve(get(p, 'Col', 'A')), curve(get(uv, 'Scr', 'X')), curve(get(uv, 'Scr', 'Y')), images[lists['Tex'][tex]]))
        shown, start, step = {}, 0.0, delay * .03 / speed
        for i in range(count * max(1, round(end / (count * step)))):
            shown.setdefault(int(start) + (start % 1 >= .5), i % count); start += step
        now = 0
        for t in range(end):
            now = shown.get(t, now); live = [p for p in parts if at(p[0], t) > 0]; assert len(live) == 1, (line, t, len(live))
            _, u, v, levels = live[0]; im = levels[0]; c = im.getpixel((int((at(u, t) + .5) * im.width), int((at(v, t) + .5) * im.height)))
            want = (now % 16 * 16, now // 16 % 16 * 16, now // 256 * 16, 255)
            assert max(abs(a - b) for a, b in zip(c, want)) <= 3, (line, t, now, c, want)
        print(f'  通过  时间线 {line}：{count} 帧 {len(parts)} 段，每 {end} 游戏帧循环，中心 ({x}, {height}) 米，大小 {size}')
    assert len(seen) == len(lists['Ptcl']) and len(set(planes)) == 1, '所有图应在同一块板上'
if __name__ == '__main__': main(sys.argv[1], [[int(a) if i in (0, 6, 7) else float(a) for i, a in enumerate(w.split('*'))] for w in sys.argv[2:]])
