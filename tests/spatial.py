"""Read exported positions and orientation independently of the plugin's transform math."""
import math, struct, subprocess, sys, wave, zipfile
from pathlib import Path
import numpy as np
from play import get, every, num, curve
from multi import rows

exe, folder, gif, jpg = sys.argv[1:]
root = Path(folder)
with wave.open(str(root / 'tone.wav'), 'wb') as file:
    file.setparams((1, 2, 44100, 0, 'NONE', 'NONE'))
    file.writeframes(np.zeros(22050, dtype='<i2').tobytes())
subprocess.run([exe, '--spatial', folder, gif, jpg, str(root / 'tone.wav')], check=True)

def transform(rx, ry, rz):
    x, y, z = map(math.radians, [rx, ry, rz])
    c, s = math.cos, math.sin
    return (np.array([[c(z),-s(z),0],[s(z),c(z),0],[0,0,1]]) @
            np.array([[c(y),0,s(y)],[0,1,0],[-s(y),0,c(y)]]) @
            np.array([[1,0,0],[0,c(x),-s(x)],[0,s(x),c(x)]]))

def check(name, targets, audio=False):
    with zipfile.ZipFile(root / (name + '.pmp')) as z:
        fx = get(z.read('effect/sprite.avfx'), 'AVFX')
        assert z.testzip() is None
        assert ('effect/sprite.scd' in z.namelist()) == audio
    models, particles, emitters = [every(fx, k) for k in ('Modl','Ptcl','Emit')]
    assert len(models) == len(targets) == len(emitters) - int(audio)
    assert len(particles) == len(every(fx, 'Tex'))
    schedule = rows(every(get(fx, 'Schd'), 'Item')[-1], 'bEna')
    assert [r['TlNo'] for r in schedule] == [0] + list(range(2, len(emitters) + 1))
    binds = every(fx, 'Bind')
    assert len(binds) == num(get(fx, 'BdCn')) == 2 + int(any(t[0] for t in targets))
    assert num(get(binds[1], 'bFTO')) == 0
    if len(binds) == 3:
        assert num(get(binds[2], 'bFTO')) == 255 and num(get(binds[2], 'bStG')) == 0
    seen = set()
    for i, (fixed, pos, size, stretch, angles, both, segments) in enumerate(targets):
        line = every(fx, 'TmLn')[schedule[i]['TlNo']]
        assert num(get(line, 'BnNo')) == num(get(line, 'Item', 'BdNo')) == (2 if fixed else 1)
        vertices = get(models[i], 'VDrw')
        assert len(vertices) == 144
        assert struct.unpack('<6H', get(models[i], 'VIdx')) == (0,1,2,1,3,2)
        matrix = transform(*angles)
        spawn = rows(every(emitters[i], 'ItPr')[-1], 'bEnb')
        assert len(spawn) == segments, (name,i,len(spawn))
        for row in spawn:
            n = row['TgtB']
            assert n not in seen
            seen.add(n)
            p = particles[n]
            assert num(get(p, 'RBDT')) == (2 if fixed else 6)
            assert num(get(p, 'CulT')) == (0 if both else 1)
            assert num(get(p, 'Data', 'MdNo')) == i
            assert num(get(p, 'TC1', 'TLst')) == n
            if fixed: assert num(get(p, 'DpOf')) == 0
            vec = lambda k: np.array([curve(get(p, k, a))[0][4] for a in 'XYZ'])
            np.testing.assert_allclose(vec('Scl'), size)
            np.testing.assert_allclose(vec('Pos'), pos if fixed else (0, pos[1], 0))
            for j, (u, v) in enumerate([(-1,-1),(1,-1),(-1,1),(1,1)]):
                xyz = np.array(struct.unpack_from('<3e', vertices, j * 36))
                assert struct.unpack_from('<2e', vertices, j * 36 + 20) == (u / 2, -v / 2)
                expected = pos + matrix @ np.array([u * size * stretch[0], v * size * stretch[1], 0])
                np.testing.assert_allclose(xyz * vec('Scl') + vec('Pos'), expected, atol=.001)
                for k, axis in [(8, 2), (12, 0)]:
                    direction = np.array(struct.unpack_from('<3B', vertices, j * 36 + k)) / 127.5 - 1
                    np.testing.assert_allclose(direction, matrix[:,axis], atol=.004)
    assert len(seen) == len(particles)
    print(name, len(models), 'planes,', len(particles), 'particles OK')

tilt = True, (.5,.9,.6), .6, (1.8,.7), (18,-42,13), True, 1
facing = False, (-.7,1.5,0), .42, (1,1), (0,0,0), True, 1
check('tilt', [tilt])
check('flat', [(True,(0,.9,0),.6,(1,1),(0,0,0),False,1)])
check('billboard', [(False,(0,.9,0),.6,(1,1),(0,0,0),True,1)])
check('mixed', [tilt, facing, (True,(-.2,2.2,-.65),.75,(1.8,.7),(18,90,13),False,6)])
check('sound', [(True,(0,.8,.6),1.2,(1.8,.7),(18,-42,13),True,6), facing], True)

for name in ['singleFX', 'effects']:
    with zipfile.ZipFile(root/(name+'.pmp')) as z:
        fx = get(z.read('effect/sprite.avfx'),'AVFX')
        assert z.testzip() is None
    delay = rows(every(get(fx,'Schd'),'Item')[-1],'bEna')
    assert [d['StTm'] for d in delay] == ([15] if name=='singleFX' else [15,30,0,0])
    binds = every(fx,'Bind')
    assert get(binds[2],'PrpS','Name').rstrip(b'\0') == b'j_te_l'
    if name == 'effects':
        assert get(binds[3],'PrpS','Name').rstrip(b'\0') == b'j_kao'
        assert [num(get(every(fx,'TmLn')[item['TlNo']], 'Item','BdNo')) for item in delay]==[2,3,1,1]
    p = get(fx,'Ptcl')
    assert num(get(p,'RMT'))==2
    assert abs(curve(get(p,'Col','SclA'))[0][-1]-.4)<.001
    assert curve(get(p,'Col','Bri'))[0][-1]==3
    assert struct.unpack_from('<2e', get(fx,'Modl','VDrw'),20)==(.5,-.5)
    for key,axis,want in [('Scl','X',.81),('Pos','Y',1.15),('Pos','X',.6),('Pos','Z',-.5),('Rot','Z',-math.pi/2)]:
        block=get(p,key,axis)
        assert num(get(block,'BvPo'))==1
        keys=curve(block)
        assert keys[-1][0]==120 and abs(keys[24][-1]-want)<.001, (key,axis,keys[24])
    print(name,'motion, mirror, blend, emission, opacity, delay, binders OK')
