"""Validate emitted sound tracks and independently decode their PCM using FFmpeg."""
import json, math, struct, subprocess, sys, zipfile
from pathlib import Path
from play import get, every, num
from multi import rows, main as check_images
import numpy as np

exe, folder, gif, jpg = sys.argv[1:]
root = Path(folder)
def ff(*args):
    return subprocess.check_output(['ffmpeg', '-v', 'error', '-y', *args])
for ext in ['mp3', 'wav', 'flac', 'm4a', 'aac', 'ogg']:
    ff('-f', 'lavfi', '-i', 'sine=frequency=440:duration=1', '-ar', '44100', str(root / ('tone.' + ext)))
subprocess.run([exe, '--sound', folder, gif, jpg], check=True)

def decode(scd):
    assert scd[:8] == b'SEDBSSCF'
    integer = lambda pos: struct.unpack_from('<I', scd, pos)[0]
    off = integer(integer(60))
    length, channels, rate, codec, _, _, sub, _ = struct.unpack_from('<8I', scd, off)
    assert (channels, rate, codec) == (2, 48000, 12)
    start = off + 32 + sub
    wave = b'WAVEfmt ' + struct.pack('<I', sub) + scd[off+32:start] + b'data' + struct.pack('<I', length) + scd[start:start+length]
    (root / 'check.wav').write_bytes(b'RIFF' + struct.pack('<I', len(wave)) + wave)
    samples = np.frombuffer(ff('-i', str(root / 'check.wav'), '-ac', '1', '-f', 'f32le', '-'), dtype='<f4')
    hz = np.argmax(abs(np.fft.rfft(samples))) * 48000 / len(samples)
    assert abs(hz - 440) < 2, hz
    return np.sqrt(np.mean(samples ** 2)), math.ceil(length // 1024 * 1012 * 30 / 48000)
for file in root.glob('*.result'):
    print(file.name, decode(file.read_bytes()))
def check(name, count, loop):
    with zipfile.ZipFile(root / name) as z:
        files = json.loads(z.read('meta.json'))['DefaultData']['Files']
        fx = get(z.read(next(k for k in z.namelist() if k.endswith('.avfx'))), 'AVFX')
        emit, lines = every(fx, 'Emit'), every(fx, 'TmLn')
        assert len(emit) == num(get(fx,'EmCn')) == count + 1
        assert len(lines) == num(get(fx,'TlCn')) == count + 2
        assert len(every(fx, 'Modl')) == count
        schedule = rows(every(get(fx,'Schd'), 'Item')[-1], 'bEna')
        assert [x['TlNo'] for x in schedule] == [0] + list(range(2, count + 2))
        assert sum(bool(every(e, 'SdNm')) for e in emit) == 1
        sound = emit[-1]
        assert num(get(sound, 'SdNo')) == num(get(sound, 'PrCn')) == 0
        path = get(sound, 'SdNm').rstrip(b'\0').decode()
        assert path.startswith('sound/vfx/') and path.endswith('.scd')
        gain, ticks = decode(z.read(files[path].replace('\\', '/')))
        assert struct.unpack('<f', get(sound, 'Life', 'Val'))[0] == ticks
        assert num(get(lines[-1], 'LpEd')) == (ticks if loop else 0)
        item = get(lines[-1], 'Item')
        assert num(get(item, 'EmNo')) == count and num(get(item,'EdTm')) == ticks
        return gain
check_images(root / 'loop.pmp', [(128, 70, 1, 1, .94, 0, 1, 1), (1, 10000, 1, 1, 1, 0, 900, 600)], sound=True)
check('eight.pmp', 8, True)
check('still.pmp', 1, False)
ratio = check('once.pmp', 1, False) / check('loop.pmp', 2, True)
assert .23 < ratio < .27, ratio
print('Volume ratio',ratio)
