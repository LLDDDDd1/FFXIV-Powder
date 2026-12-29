"""一次跑完全部离线测试：python tests\\run_all.py [桌面版 exe]
素材自动生成，结果放在新的临时目录，不改动工程、桌面版和 Penumbra。需要 .NET 10 SDK、Python 3、Pillow、numpy、FFmpeg。
找不到桌面版时跳过与桌面版的比对，并在结尾说明。"""
import glob, os, subprocess, sys, tempfile
from concurrent.futures import ThreadPoolExecutor
from PIL import Image

here = os.path.dirname(os.path.abspath(__file__))
desktop = sys.argv[1] if len(sys.argv) > 1 else os.environ.get('POWDER_DESKTOP', '')
work = tempfile.mkdtemp(prefix='PowderGif测试_'); at = lambda *p: os.path.join(work, *p)
env = {**os.environ, 'PYTHONIOENCODING': 'utf-8', 'PYTHONDONTWRITEBYTECODE': '1'}
print('结果目录', work)

def material(count, delay):
    """颜色约定见 play.py"""
    f = [Image.new('RGB', (48, 48), (i % 16 * 16, i // 16 % 16 * 16, i // 256 * 16)) for i in range(count)]
    file = at(f'{count}_{delay}.gif'); f[0].save(file, save_all=True, append_images=f[1:], duration=delay, loop=0, optimize=False); return file
def run(name, *cmd):
    os.makedirs(at(name), exist_ok=True)
    r = subprocess.run([c.replace('{dir}', at(name)) for c in cmd], capture_output=True, env=env, cwd=here)
    out = r.stdout + r.stderr
    try: text = out.decode('utf-8')
    except UnicodeDecodeError: text = out.decode('gbk', 'replace')
    open(at(name + '.log'), 'w', encoding='utf-8').write(text)
    print('  通过 ' if r.returncode == 0 else '  失败 ', name, flush=True)
    if r.returncode: print(text[-1500:])
    return r.returncode == 0

build = subprocess.run(['dotnet', 'build', os.path.join(here, 'Check.csproj'), '-c', 'Release', '-v', 'q', '-o', at('check')], capture_output=True)
if build.returncode: sys.exit('测试程序编译失败\n' + build.stdout.decode('gbk', 'replace')[-2000:])
C, py = at('check', 'Check.exe'), sys.executable
sizes = [(126, 70), (127, 70), (128, 70), (140, 10), (512, 30), (1000, 40), (1936, 30), (2100, 30)]
G = {s: material(*s) for s in sizes}
still = at('静态.jpg'); Image.new('RGB', (900, 600)).save(still, quality=95)

first = [('Sound', py, 'sound.py', C, '{dir}', G[128, 70], still), ('Clipboard', C, '--paste', '{dir}', G[126, 70]), ('Setup', C, '--setup', '{dir}'), ('布局', C, '--stage'), ('边界', C, '--limits', *G.values()), ('格式', py, 'formats.py', C, '{dir}'),
    ('图库', C, '--gallery', '{dir}', G[126, 70], G[128, 70]), ('缓存', C, '--cache', '{dir}', G[126, 70], G[1000, 40], still),
    ('安装', C, '--install', G[1000, 40], '{dir}', still), ('亮度', C, '--dim', G[126, 70]),
    ('多图导出', C, '--multi', at('多图.pmp'), still + '*1*1.23*2.31*0', G[140, 10] + '*1*0.5*2.6*-1.9', G[1000, 40] + '*3*0.4*0.7*-1.6', G[126, 70] + '*0.5*0.1*-1*6')]
first.append(('Spatial', py, 'spatial.py', C, '{dir}', G[128, 70], still))
skipped = []
if sqpack := os.environ.get('POWDER_SQPACK'):
    first.append(('Carriers', C, '--carriers', sqpack, '{dir}', still))
else: skipped.append('载体扫描（设置 POWDER_SQPACK 指向游戏 sqpack 目录）')
if os.path.exists(desktop):
    def compare(gif):
        base = at(os.path.basename(gif) + '.基准.pmp')
        subprocess.run([desktop, '--export', gif, base, '动图测试', '测试', '第一行\n第二行'], capture_output=True)
        return run('桌面版比对 ' + os.path.basename(gif), C, gif, base, '{dir}')
    gifs = [g for g in glob.glob(os.path.join(os.path.dirname(desktop), '..', '..', 'tests', '*.gif')) if 1 < Image.open(g).n_frames <= 127]
else: gifs = []
if not gifs: skipped.append('桌面版比对（没有找到桌面版或它的测试 GIF）')
with ThreadPoolExecutor(4) as pool:
    ok = list(pool.map(lambda a: run(*a), first))
    ok += pool.map(compare, gifs) if gifs else []
    play = [('播放 %d帧 %s倍速' % (c, v), py, 'play.py', at(f'{c}_{d}.{v}.pmp'), str(c), str(d), str(v)) for c, d in sizes if c <= 1936 for v in (1, 3)]
    play.append(('多图核对', py, 'multi.py', at('多图.pmp'), '1*10000*1*1.23*2.31*0*900*600', '140*10*1*0.5*2.6*-1.9*1*1', '1000*40*3*0.4*0.7*-1.6*1*1', '126*70*0.5*0.1*-1*6*1*1'))
    ok += pool.map(lambda a: run(*a), play)
print(f'{sum(ok)} / {len(ok)} 项通过', *('跳过：' + s for s in skipped), sep='\n')
sys.exit(not all(ok))
