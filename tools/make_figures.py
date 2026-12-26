"""从游戏原版素体生成预览用的人物轮廓：python make_figures.py <模型目录> <输出目录>
模型目录放 cXXXXe0000_{top,dwn,glv,sho}.mdl、cXXXXf0001_fac.mdl、cXXXXh0001_hir.mdl。
输出 白色+透明度 PNG，每米 200 像素，宽 1.8 米、高 2.4 米，脚底在图片下边缘。需要 numpy、Pillow。"""
import math, os, struct, sys
import numpy as np
from PIL import Image, ImageDraw

SCALE, WIDTH, HEIGHT, SS = 200, 1.8, 2.4, 4
# 体型：手臂从 x 开始，绕 (x, y) 向下转的角度
BODIES = {'0101': (.17, 1.42, 27), '0201': (.13, 1.32, 27), '0901': (.30, 1.78, 24), '1101': (.085, .60, 22)}

def triangles(path):
    """最高精度那一级的顶点坐标与三角形"""
    d = open(path, 'rb').read()
    decls = struct.unpack_from('<H', d, 12)[0]; vertex, index = struct.unpack_from('<I', d, 16)[0], struct.unpack_from('<I', d, 28)[0]
    p = 68 + decls * 136; p += 8 + struct.unpack_from('<I', d, p + 4)[0]
    count, elements, flags = struct.unpack_from('<H', d, p + 4)[0], struct.unpack_from('<H', d, p + 24)[0], d[p + 27]
    p += 56 + elements * 32; first, used = struct.unpack_from('<HH', d, p)
    p += 180 + (120 if flags & 0x10 else 0)
    for m in range(first, first + used):
        at = p + m * 36
        n, ic, start = struct.unpack_from('<H', d, at)[0], *(struct.unpack_from('<I', d, at + o)[0] for o in (4, 16))
        for k in range(17):
            stream, offset, kind, usage = struct.unpack_from('<4B', d, 68 + m * 136 + k * 8)
            if usage == 0: break
        base = vertex + struct.unpack_from('<I', d, at + 20 + stream * 4)[0] + offset; step = d[at + 32 + stream]
        form = {2: '<3f', 3: '<3f', 14: '<3e'}[kind]
        yield np.array([struct.unpack_from(form, d, base + v * step) for v in range(n)]), np.frombuffer(d, '<u2', ic, index + start * 2).reshape(-1, 3)

def lower(points, x0, y0, degrees):
    side, x = np.sign(points[:, 0]), abs(points[:, 0])
    angle = np.radians(degrees) * np.clip((x - x0) / (.35 * x0) + .3, 0, 1) * (x > x0 * .9)
    dx, dy = x - x0, points[:, 1] - y0
    points[:, 0] = side * np.where(angle > 0, x0 + dx * np.cos(angle) + dy * np.sin(angle), x)
    points[:, 1] = np.where(angle > 0, y0 + dy * np.cos(angle) - dx * np.sin(angle), points[:, 1])

def main(source, output):
    for body, arm in BODIES.items():
        im = Image.new('L', (round(WIDTH * SCALE * SS), round(HEIGHT * SCALE * SS))); draw = ImageDraw.Draw(im)
        for part in ('e0000_top', 'e0000_dwn', 'e0000_glv', 'e0000_sho', 'f0001_fac', 'h0001_hir'):
            for points, faces in triangles(os.path.join(source, f'c{body}{part}.mdl')):
                points = points.astype(float)
                if part in ('e0000_top', 'e0000_glv'): lower(points, *arm)
                x, y = (points[:, 0] + WIDTH / 2) * SCALE * SS, im.height - points[:, 1] * SCALE * SS
                for f in faces: draw.polygon([(x[i], y[i]) for i in f], fill=255, outline=255)
        alpha = im.resize((im.width // SS, im.height // SS), Image.LANCZOS)
        box = alpha.getbbox(); print(body, f'高 {(alpha.height - box[1]) / SCALE:.2f} 米，宽 {(box[2] - box[0]) / SCALE:.2f} 米')
        out = Image.new('RGBA', alpha.size, 'white'); out.putalpha(alpha); out.save(os.path.join(output, f'c{body}.png'), optimize=True)
main(*sys.argv[1:])
