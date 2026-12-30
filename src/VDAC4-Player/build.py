"""Build the portable i686 decoder bridge. No downloads, guest binaries or audio files."""
import concurrent.futures
import hashlib
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parent
DIGEST = '864a22525058d0ccc477fddad5dd6130c7d5755ffa21d56959f5bf3f3c6b958b'
INC = ('sdk stubs tracker tracker/include tsf/include libxmp/include libxmp/src '
       'libxmp/esp foxen_flac stb_vorbis').split()
INC += ['saasound','ymfm/include','mods/tsfm/ymfm','crsid']
MODULES = 'tracker midi ogg flac sid'.split()
SOURCES = ['tracker/tracker.cpp', 'mods/tracker/it_stream.c', 'tsf/tsf.c',
           'foxen_flac/foxen-flac.c', 'stb_vorbis/stb_vorbis_vdac4.c', 'bridge.c',
           'mods/tsfm/ay_players.cpp', 'mods/tsfm/tfc.cpp', 'mods/tsfm/tfd.cpp',
           'mods/tsfm/ayumi/ayumi.c', 'mods/tsfm/ymfm/ymfm_opn.cpp', 'mods/tsfm/ymfm/ymfm_ssg.cpp',
           'mods/saa/etracker.cpp', 'mods/opl/mwm.cpp', 'mods/opl/mfm.cpp', 'mods/opl/em_inflate.c']
SOURCES += ['saasound/'+name+'.cpp' for name in ('SAAAmp','SAADevice','SAAEnv','SAAFreq','SAANoise')]
SOURCES += ['ymfm/src/'+name+'.cpp' for name in ('ymfm_opl','ymfm_pcm','ymfm_adpcm','fast_opl')]


def build(zig, target, tmp):
    archive = ROOT/'sources.zip'
    if hashlib.sha256(archive.read_bytes()).hexdigest() != DIGEST:
        raise ValueError('inconsistent vendor sources')
    with zipfile.ZipFile(archive) as vendor:
        vendor.extractall(tmp)
    shutil.copyfile(ROOT/'bridge.c', tmp/'bridge.c')
    flags = ['-target', 'x86-windows-gnu', '-mcpu=pentium4', '-O2', '-ffp-contract=off',
             '-fno-strict-aliasing', '-fwrapv', '-DNDEBUG', '-DTRACKER_ELF_MODULE',
             '-DLIBXMP_STATIC', '-DLIBXMP_NO_DEPACKERS', '-DLIBXMP_ESP_MODULE',
             '-fno-ident', '-g0'] + ['-I'+d for d in INC]
    files = {f: [] for f in SOURCES}
    for mod in MODULES:
        files[f'mods/{mod}/{mod}_source.c'] = ['-Dmain=source_'+mod]
    for mod in ['saa', 'opl', 'tsfm']:
        files[f'mods/{mod}/{mod}_source.cpp'] = ['-Dmain=source_'+mod]
    for f in (tmp/'libxmp/sources.txt').read_text().split():
        files['libxmp/'+f] = ['-Dfopen=zx_no_files']

    def compile_unit(item):
        i, f = item
        cc = ['cc', '-std=gnu11'] if f.endswith('.c') else [
            'c++', '-std=gnu++17', '-fno-exceptions', '-fno-rtti', '-fno-threadsafe-statics']
        out = f'd{i}.o'
        warnings = ['-w'] if f != 'bridge.c' else ['-Wall']
        subprocess.run([zig, *cc, *flags, *files[f], *warnings, '-c', f, '-o', out], cwd=tmp, check=True)
        return out

    with concurrent.futures.ThreadPoolExecutor(5) as pool:
        objs = list(pool.map(compile_unit, enumerate(files)))
    subprocess.run([zig, 'c++', *flags, '-shared', '-s',
                    '-o', 'vdac4_player.dll', *objs], cwd=tmp, check=True)
    shutil.copyfile(tmp/'vdac4_player.dll', target)
    print('VDAC4 x86', len(objs), hashlib.sha256(target.read_bytes()).hexdigest())


if __name__ == '__main__':
    with tempfile.TemporaryDirectory(prefix='v4src-') as work:
        build(str(Path(sys.argv[1]).resolve()), Path(sys.argv[2]).resolve(), Path(work))
