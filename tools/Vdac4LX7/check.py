"""Offline test for an audited application. No write access to guest media."""
from pathlib import Path
import hashlib, struct, subprocess, sys
exe = Path(sys.argv[1]).resolve()
elf = Path(sys.argv[2]).read_bytes()
assert hashlib.sha256(elf).hexdigest() == "fdbde20db6a12ccf9e0489737fec2d3b52747e92dd8513398a6b095a7c603ca7"

def session(b, commands=b"", probe=False, prefix=b""):
    return subprocess.run([exe]+(["--probe"] if probe else []),
        input=prefix+struct.pack("<I12s", len(b), b"BOING.ELF")+b+commands,
        capture_output=True, timeout=12, creationflags=getattr(subprocess,"CREATE_NO_WINDOW",0))

probe=session(elf,probe=True)
assert probe.returncode==0 and len(probe.stdout)==98304
assert hashlib.sha256(probe.stdout).hexdigest()=="ec1b4071a91c2652f4019fc12df42191330aea10292f4311c9937da500cbfd8b"
print("PASS QEMU and analytic wall", probe.stderr.decode().strip())
for i in [0,18,24,32,46]:
    buf=bytearray(elf)
    buf[i:i+4]=b"\xff"*4
    q=session(buf,b"\0")
    assert q.returncode!=0 and not q.stdout
print("PASS invalid ELF headers rejected by isolated worker")
previous=None
for prefix in (b"", b"\xef\xbb\xbf"):
    run=session(elf,b"\1"*355+b"\0", prefix=prefix)
    assert run.returncode==0 and run.stdout.endswith(b"STOP")
    b=run.stdout
    n,=struct.unpack_from("<I",b)
    assert b[4:4+n]==b"boing\x001.1\x00"
    pos=4+n
    ft,pcm=bytearray(),bytearray()
    for i in range(356):
        l,m=struct.unpack_from("<II",b,pos)
        pos+=8
        ft.extend(b[pos:pos+l])
        pos+=l
        assert m==(12 if i==0 else 1)*(8+441*8)
        pcm.extend(b[pos:pos+m])
        pos+=m
    assert pos+4==len(b)
    assert previous in (None,b)
    previous=b
    print("PASS UTF8 preamble" if prefix else "PASS plain pipe", "7100 ms, graceful stop, FT",hashlib.sha256(ft).hexdigest(),"PCM",hashlib.sha256(pcm).hexdigest())

# ROOMTEST needs a bidirectional FT host during playback. Its initial
# descriptor, Z80 callback and a stop during Tang load need no device.
if len(sys.argv)>3:
    room=Path(sys.argv[3]).read_bytes()
    assert hashlib.sha256(room).hexdigest()=="40d18f4ba45a56d055b1d40b43f8d14b3e33ed6028315bbc21103a2ce140bb53"
    identity=b"roomtest\x000.4\x00"
    initial=struct.pack("<I",len(identity))+identity+bytes(8)
    for prefix in (b"",b"\xef\xbb\xbf"):
        boot=prefix+struct.pack("<I12s",len(room),b"ROOMTEST.ELF")+room
        for keys in (b"",b"\2\x10\0\0\2\0\0\0"):
            proc=subprocess.run([exe],input=boot+keys+b"\0",capture_output=True,timeout=10,
                 creationflags=getattr(subprocess,"CREATE_NO_WINDOW",0))
            assert proc.returncode==0 and proc.stdout==initial+b"\xf1\1"*(len(keys)//4)+b"STOP",proc.stderr
    print("PASS ROOMTEST descriptor, key press/release, stop before FT open, with and without BOM")

# Optional original local app. No WAD, game data or host filesystem service.
if len(sys.argv)>4:
    image=Path(sys.argv[4]).read_bytes()
    assert hashlib.sha256(image).hexdigest()=="dce200de6edd77176c059a84b5710b89bb634c7206ccb520f6a5225528709849"
    identity=b"doom\x001.4.5\x00"
    initial=struct.pack("<I",len(identity))+identity+bytes(12)
    header=struct.pack("<I12s",len(image),b"DOOM.ELF")+image
    request=lambda op,data=b"":struct.pack("<BBH",3,op,len(data))+data
    def response(op,data):
        return struct.pack("<IBH",len(data)+3,op,len(data))+data
    # Invalid selection, unused command, 8 KiB media with no pending read,
    # then repeated status. None must arm a read or end the session.
    cmds=request(0x70)+request(0x72)+request(0x71,bytes(8197))+request(0x73)*32
    expect=response(0xf0,b"\0")+bytes(4)+response(0xf1,b"\0")+response(0xf3,b"\0\1"+bytes(4))*32
    for prefix in (b"",b"\xef\xbb\xbf"):
        p=subprocess.run([exe],input=prefix+header+cmds+b"\0",capture_output=True,timeout=10,
                         creationflags=getattr(subprocess,"CREATE_NO_WINDOW",0))
        assert p.returncode==0 and p.stdout==initial+expect+b"STOP",(p.stderr,p.stdout[:72])
    print("PASS DOOM 1.4.5 descriptor, rejected selection, unsupported command, unsolicited DMA, status x32, stop with and without BOM")
