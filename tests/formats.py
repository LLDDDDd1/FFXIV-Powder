"""图片格式测试：python formats.py <Check.exe> <空的临时目录>
用 Pillow 生成素材，再逐帧逐像素比对插件的解码结果。动图用 film() 按 APNG 规范直接计算，
因为 Pillow 叠加半透明帧时会混淡透明度，ffmpeg 还原到上一帧的结果也与规范不同。需要 numpy、Pillow。"""
import io, os, random, struct, subprocess, sys, zlib
import numpy as np
from PIL import Image, ImageDraw, ImageOps

check, folder = sys.argv[1], sys.argv[2]
random.seed(5)
def path(name): return os.path.join(folder, name)
def art(size, alpha=True, seed=0):
    r = random.Random(seed); im = Image.new('RGBA', size, (0, 0, 0, 0) if alpha else (240, 230, 210, 255)); d = ImageDraw.Draw(im)
    for _ in range(9):
        x, y = r.randrange(size[0]), r.randrange(size[1]); s = r.randrange(6, 40)
        d.ellipse((x - s, y - s, x + s, y + s), fill=(r.randrange(256), r.randrange(256), r.randrange(256), r.choice((255, 255, 128, 40)) if alpha else 255))
    return im
def film(file):
    """规范 https://www.w3.org/TR/png-3/ 的直接实现，返回每帧预乘 RGBA 浮点画面"""
    d = open(file, 'rb').read(); i = 8; common = []; frames = []; head = b''
    pack = lambda t, b: struct.pack('>I', len(b)) + t + b + struct.pack('>I', zlib.crc32(t + b))
    while i < len(d):
        n, t = struct.unpack_from('>I4s', d, i); b = d[i + 8:i + 8 + n]; i += n + 12
        if t == b'IHDR': head = b
        elif t in (b'PLTE', b'tRNS'): common.append(pack(t, b))
        elif t == b'fcTL': frames.append([b, b''])
        elif t == b'IDAT' and frames: frames[-1][1] += b
        elif t == b'fdAT': frames[-1][1] += b[4:]
    w, h = struct.unpack_from('>II', head); canvas = np.zeros((h, w, 4)); out = []
    for k, (c, data) in enumerate(frames):
        fw, fh, x, y = struct.unpack_from('>4I', c, 4); dispose, blend = c[24], c[25]
        png = b'\x89PNG\r\n\x1a\n' + pack(b'IHDR', c[4:12] + head[8:]) + b''.join(common) + pack(b'IDAT', data) + pack(b'IEND', b'')
        new = np.array(Image.open(io.BytesIO(png)).convert('RGBA')).astype(float); new[..., :3] *= new[..., 3:] / 255
        before = canvas.copy(); area = canvas[y:y + fh, x:x + fw]
        area[:] = new + area * (1 - new[..., 3:] / 255) if blend else new
        out.append(canvas.copy())
        if dispose == 1 or dispose == 2 and k == 0: area[:] = 0
        elif dispose == 2: canvas = before
    return out
good = []
def save(name, im, **kw): im.save(path(name), **kw); good.append(name)

for blend in (0, 1):
    for dispose in (0, 1, 2):
        f = [art((97, 61), seed=i) for i in range(12)]
        save(f'叠加{blend}还原{dispose}.png', f[0], save_all=True, append_images=f[1:], duration=[33.3, 50, 10] * 4, disposal=dispose, blend=blend)
f = [art((80, 80), seed=i) for i in range(6)]
save('混合.apng', f[0], format='PNG', save_all=True, append_images=f[1:], duration=40, disposal=[0, 2, 1, 0, 2, 0], blend=[0, 1, 1, 0, 1, 1])
save('隐藏默认图.png', art((80, 80), seed=99), save_all=True, append_images=f, duration=70, default_image=True)
base = Image.new('RGB', (480, 80)); [base.paste(x.convert('RGB'), (i * 80, 0)) for i, x in enumerate(f)]; base = base.quantize(256)
g = [x.convert('RGB').quantize(palette=base) for x in f]  # 各帧必须共用一个调色板
save('调色板动图.png', g[0], save_all=True, append_images=g[1:], duration=60)
move = []
for i in range(20):
    m = Image.new('RGBA', (120, 90), (20, 90, 160, 255)); ImageDraw.Draw(m).rectangle((i * 4, 30, i * 4 + 20, 55), fill=(250, 200, 40, 255)); move.append(m)
save('局部更新.png', move[0], save_all=True, append_images=move[1:], duration=30)
save('静态透明.png', art((150, 90))); save('静态不透明.png', art((90, 150), False).convert('RGB'))
save('静态调色板.png', art((90, 90), False).convert('RGB').quantize(16)); save('静态灰度.png', art((90, 90), False).convert('L'))
save('灰度透明.png', art((90, 90)).convert('LA'))
p = art((90, 90), False).convert('RGB').quantize(16); save('调色板透明.png', p, transparency=3)
j = art((120, 70), False).convert('RGB'); save('照片.jpg', j, quality=95); save('灰度.jpg', j.convert('L'), quality=95)
for o in range(1, 9): e = Image.Exif(); e[0x112] = o; save(f'方向{o}.jpg', j, quality=95, exif=e)
os.replace(path('静态透明.png'), path('扩展名不对.jpg')); good[good.index('静态透明.png')] = '扩展名不对.jpg'

subprocess.run([check, '--frames', *map(path, good)], check=True)
for name in good:
    raw = open(path(name) + '.raw', 'rb').read(); w, h, n = struct.unpack_from('<3i', raw); delays = struct.unpack_from(f'<{n}i', raw, 12)
    im = Image.open(path(name)); hidden = 1 if getattr(im, 'default_image', False) else 0
    count = getattr(im, 'n_frames', 1) - hidden; assert n == count, (name, n, count)
    worst, total = 0, 0
    movie = film(path(name)) if n > 1 else None; assert movie is None or len(movie) == n
    for i in range(n):
        if n > 1: im.seek(i + hidden); total += im.info['duration']
        ref = (movie[i] if n > 1 else np.array(ImageOps.exif_transpose(im).convert('RGBA'))).astype(float); assert ref.shape == (h, w, 4), (name, ref.shape, w, h)
        if n == 1: ref[..., :3] *= ref[..., 3:] / 255  # film() 已经是预乘
        got = np.frombuffer(raw, 'u1', w * h * 4, 12 + n * 4 + i * w * h * 4).reshape(h, w, 4)[..., [2, 1, 0, 3]].astype(float)
        worst = max(worst, np.abs(ref - got).max())
    limit = 6 if name.startswith(('照片', '灰度.jpg', '方向')) else 3  # JPG 解码器之间允许舍入差
    assert worst <= limit, f'{name} 最大误差 {worst}'
    assert n == 1 and delays == (10000,) or abs(sum(delays) - total) <= 1, (name, delays, total)
    print(f'  通过  {name}：{w}×{h}，{n} 帧，最大误差 {worst:.1f}')

# 坏文件
data = open(path('局部更新.png'), 'rb').read()
open(path('截断.png'), 'wb').write(data[:len(data) * 2 // 3])
k = data.index(b'fcTL', data.index(b'fcTL') + 4); body = bytearray(data[k:k + 30]); struct.pack_into('>I', body, 4 + 12, 5000)
open(path('越界.png'), 'wb').write(data[:k] + bytes(body) + struct.pack('>I', zlib.crc32(body)) + data[k + 34:])
open(path('文本.png'), 'wb').write('这不是图片'.encode()); open(path('空文件.jpg'), 'wb').close()
art((50, 50)).save(path('其他格式.bmp'))
subprocess.run([check, '--bad', *map(path, ('截断.png', '越界.png', '文本.png', '空文件.jpg', '其他格式.bmp'))], check=True)
