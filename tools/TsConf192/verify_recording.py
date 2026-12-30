"""Verify the C# probe against a disposable extracted copy of the Host.

Run on Windows with Python 3 and FFmpeg 7+ containing the selected encoders.
Pass: ffmpeg.exe ffprobe.exe FrameRecorderProbe.exe NEW_DIRECTORY [--long]
The output directory must not exist. Tests create synthetic clips and leave
them in the chosen directory. No audio devices or running VM required.
"""
from pathlib import Path
import subprocess as sp
import sys
import struct
import json
import hashlib

ff, fp, exe, dst = sys.argv[1:5]
work = Path(dst).resolve()
work.mkdir()
def capture(args):
    p = sp.run(args, stdout=sp.PIPE, check=True, timeout=90)
    return p.stdout

def info(path):
    options = 'stream=codec_name,codec_type,width,height,nb_read_packets,sample_rate,channels,pix_fmt,avg_frame_rate,duration'
    result = capture([fp,'-v','error','-count_packets','-show_entries',options,'-of','json',str(path)])
    return json.loads(result)['streams']

def check_audio(path, n, lossless=True):
    data = capture([ff,'-v','error','-i',str(path),'-map','0:a:0','-f','s16le','pipe:1'])
    if lossless:
        assert len(data) == 882 * 4 * n, (path, len(data), 882 * 4 * n)
        pattern = b''.join(struct.pack('<HH',(f*137+11)&65535,(~(f*137+11))&65535)
                           for f in range(65536))
        repeat = pattern * (len(data)//len(pattern)+1)
        assert data == repeat[:len(data)], 'audio differs'
    else:
        # AAC can have up to one padded block. Check container duration separately.
        assert abs(len(data) - 882 * 4 * n) < 4 * 1024
    return hashlib.sha256(data).hexdigest()

def check_video(path, n, h, option):
    args = [ff,'-v','error','-i',str(path),'-map','0:v:0','-pix_fmt','bgr24','-f',
            'rawvideo','-fps_mode','passthrough','pipe:1']
    width, height = {0:(256,192),720:(1280,720),1080:(1920,1080)}[h]
    proc = sp.Popen(args, stdout=sp.PIPE)
    try:
        for f in range(n):
            frame = proc.stdout.read(width*height*3)
            assert len(frame) == width*height*3, (f, len(frame), width*height*3)
            if option == 'raw':
                expected = bytes(c for y in range(height) for x in range(width)
                                 for c in (x, y, f & 255))
                assert frame == expected, f
                continue
            row = frame[width*height*3//2:width*height*3//2+width*3]
            x = width//2*3
            expected = bytes((0xc0, 0x80, 0x30^(f&0x7f)))
            if path.suffix == '.mkv':
                assert row[x:x+3] == expected, (row[x:x+3], expected, f)
                wide = (f//15)%4 == 3 and option not in ('fixed', 'wide')
                if h and not wide:
                    assert row[:width//8*3] == bytes(width//8*3), 'left pillar'
                    assert row[-width//8*3:] == bytes(width//8*3), 'right pillar'
                if h and wide:
                    assert row[:3] == expected, '16:9 image width'
            else:
                assert max(abs(p-q) for p,q in zip(row[x:x+3],expected)) < 12, f
        assert proc.stdout.read() == b''
        assert proc.wait(timeout=15) == 0
    finally:
        if proc.poll() is None:
            proc.kill()
        proc.wait(timeout=15)
        proc.stdout.close()

def run(name, h, n, option='modes', extra='-', nvenc=0, ms=20, expected_exit=0):
    path = work / name
    cmd = [exe, ff, str(path), str(h), extra, str(nvenc), str(n), str(ms), option]
    r = sp.run(cmd, stdout=sp.PIPE, stderr=sp.STDOUT, timeout=max(50,n*ms/1000+60))
    print(name, r.stdout.decode('utf-8','replace').strip(), flush=True)
    assert r.returncode == expected_exit, r.returncode
    if expected_exit:
        return
    streams = info(path)
    print(streams, flush=True)
    a = [s for s in streams if s['codec_type']=='audio'][0]
    assert a['channels'] == 2 and a['sample_rate'] == '44100'
    if path.suffix == '.mp4':
        assert a['codec_name'] == 'aac' and abs(float(a['duration'])-n/50)<0.001
    else:
        assert a['codec_name'] == ('pcm_s16le' if path.suffix == '.wav' else 'flac')
    digest = check_audio(path,n,path.suffix!='.mp4')
    if path.suffix in ('.mkv','.mp4'):
        v = [s for s in streams if s['codec_type']=='video'][0]
        assert int(v['nb_read_packets']) == n
        assert v['avg_frame_rate'] == '50/1'
        assert (v['width'],v['height']) == {0:(256,192),720:(1280,720),1080:(1920,1080)}[h]
        assert v['codec_name'] == ('h264' if path.suffix == '.mp4' else 'ffv1')
        if path.suffix == '.mp4':
            assert abs(float(v['duration'])-n/50)<0.001
        check_video(path,n,h,option)
    print('decoded PCM SHA256', digest, flush=True)
    if extra != '-':
        print('sidecar PCM SHA256',check_audio(path.with_suffix('.'+extra),n),flush=True)

run('raw.mkv',0,8,'raw')
run('one.mkv',0,1)
run('modes.mkv',720,64,extra='wav')
run('pause.mkv',1080,64,'pause',extra='flac')
run('mp4.mp4',1080,64,extra='flac',nvenc=1)
run('software.mp4',720,64)
run('audio.wav',0,5)
run('audio.flac',0,5)
run('empty.mp4',0,0,expected_exit=1)
assert not (work/'empty.mp4').exists()
run('rate.mkv',0,5,'rate',expected_exit=1)
check_audio(work/'rate.mkv',2)
# Existing sidecar and main file both prevent replacement.
run('audio.mkv',0,1,extra='wav',expected_exit=2)
assert not (work/'audio.mkv').exists()
run('audio.wav',0,10,expected_exit=2)
check_audio(work/'audio.wav',5)
if '--long' in sys.argv:
    run('minute.mkv',0,3000,'fixed',extra='flac',ms=12)
    run('wide.mkv',1080,150,'wide')
print('PASS: frame counts, RGB, aspect, stereo PCM, pause, mode change and file protection.')
