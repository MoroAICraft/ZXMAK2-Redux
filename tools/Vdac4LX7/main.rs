//! Experimental VDAC4 application worker. Binary pipe only, no guest file/network API.
mod libc;
mod memory;
mod services;
use memory::*;
use std::io::{self, Read, Write};
use xtensa_lx7::{Core, Cpu};
const SWAP: u32 = 0x302054;
fn put(vec: &mut Vec<u8>, n: u32) {
    vec.extend(n.to_le_bytes())
}
type Windows = Vec<(u32, u32, [u32; 12])>;
// The firmware normally installs exception vectors for spilling the oldest
// live register window and bringing it back on RETW. The application ABI
// does not inspect spill slots, so keep the spill stack private per task.
fn window_trap(c: &mut Cpu, frames: &mut Windows, code: u32) -> bool {
    use xtensa_lx7::state::ps;
    let count = code & 255;
    if !(1..=3).contains(&count) {
        return false;
    }
    match code >> 8 {
        2 => {
            assert!(frames.len() < 512);
            let mut save = [0; 12];
            for i in 0..4 * count {
                save[i as usize] = c.get_ar(i as u8)
            }
            frames.push((c.windowbase, count, save));
            c.windowstart &= !(1 << c.windowbase);
        }
        3 => {
            let (wb, n, save) = frames.pop().expect("LX7 spill underflow");
            assert_eq!((wb, n), (c.windowbase, count));
            for i in 0..4 * count {
                c.set_ar(i as u8, save[i as usize])
            }
            c.windowstart |= 1 << c.windowbase;
        }
        _ => return false,
    }
    c.windowbase = (c.ps & ps::OWB_MASK) >> ps::OWB_SHIFT;
    c.ps &= !ps::EXCM;
    c.pc = c.epc[1];
    true
}
struct Task {
    cpu: Cpu,
    wake: u32,
    id: u32,
    wait: u32,
    result: u8,
    windows: Windows,
    jump: Option<(u32, Box<Cpu>, Windows)>,
}
impl Task {
    fn new(entry: u32, args: &[u32], id: u32) -> Self {
        let mut c = Cpu::new(id);
        c.pc = CALL;
        c.ps = 0x4000f;
        c.windowstart = 1;
        c.cpenable = 1;
        c.set_ar(1, ARGS + 0xe000 + id * 0x8000);
        c.set_ar(8, entry);
        for (i, &v) in args.iter().enumerate() {
            c.set_ar(10 + i as u8, v);
        }
        Self {
            cpu: c,
            wake: 0,
            id,
            wait: 0,
            result: 0,
            windows: vec![],
            jump: None,
        }
    }
}
struct App {
    mem: Ram,
    imports: Vec<String>,
    now: u32,
    heap: u32,
    stop: u32,
    command: u32,
    reply: Option<[u8; 2]>,
    svc: services::Services,
    extended: bool,
    stopping: bool,
    jobs: Vec<Task>,
    uid: u32,
    ft: Vec<u8>,
    audio: Vec<u8>,
    pcm: bool,
    rate: u32,
    written: u64,
    first_write: u32,
    swap_until: u32,
    opened: bool,
    insns: u64,
    probe: bool,
    observed: bool,
}
impl App {
    fn new(mut mem: Ram, probe: bool) -> Self {
        Self {
            imports: std::mem::take(&mut mem.imports),
            mem,
            now: 0,
            heap: DATA + 0x100000,
            stop: 0,
            command: 0,
            reply: None,
            svc: services::Services::default(),
            extended: false,
            stopping: false,
            jobs: vec![],
            uid: 0,
            ft: vec![],
            audio: vec![],
            pcm: false,
            rate: 0,
            written: 0,
            first_write: 0,
            swap_until: 0,
            opened: false,
            insns: 0,
            probe,
            observed: false,
        }
    }
    // An FT read is a barrier. Flush the preceding SPI transactions, then
    // wait for the real emulator device to return the word at this tick.
    fn ft_read(&mut self, addr: u32) -> u32 {
        assert!(self.interactive() && self.reply.is_none());
        if self.stopping {
            return 0;
        }
        let mut out = io::stdout().lock();
        out.write_all(&(self.ft.len() as u32).to_le_bytes())
            .unwrap();
        out.write_all(&u32::MAX.to_le_bytes()).unwrap();
        out.write_all(&self.now.to_le_bytes()).unwrap();
        out.write_all(&addr.to_le_bytes()).unwrap();
        out.write_all(&self.ft).unwrap();
        out.flush().unwrap();
        self.ft.clear();
        let mut word = [0; 4];
        io::stdin().read_exact(&mut word).unwrap();
        u32::from_le_bytes(word)
    }
    fn interactive(&self) -> bool {
        self.command != 0
    }
    fn dispatch(&mut self, packet: &[u8; 3]) -> [u8; 2] {
        assert!(self.interactive() && self.svc.unlocked());
        let data = ARGS + 0x400;
        self.mem.out(data, packet.len()).copy_from_slice(packet);
        assert!(self.callback(0xe0, data, 3));
        self.reply.take().expect("missing guest reply")
    }
    fn run(&mut self, job: &mut Task, limit: u64) -> Option<u32> {
        let cutoff = self.insns + limit;
        let c = &mut job.cpu;
        let slice = self.extended && job.id != 0;
        let quantum = self.insns + 150_000;
        while self.insns < cutoff {
            // Long computations must not starve audio or the command loop.
            // These SDK tasks never yield while inside a critical section.
            if slice && self.insns >= quantum && self.svc.unlocked() {
                job.wake = self.now + 1;
                return None;
            }
            let at = c.pc;
            if at == CALL + 3 {
                return Some(c.get_ar(10));
            }
            if at >= GATE && at < CODE {
                assert!((at - GATE) % 8 == 0);
                let mut a = [0u32; 6];
                for i in 0..6 {
                    a[i] = c.arg(&mut self.mem, i);
                }
                let base = ((c.ps >> 16) & 3) as u8 * 4;
                let val = if at >= IMPORT {
                    let name = &self.imports[((at - IMPORT) / 8) as usize];
                    let x = f32::from_bits(a[0]);
                    let y = f32::from_bits(a[1]);
                    if self.probe && !self.observed && name == "__divsf3" {
                        self.observed = true;
                        let data = self.mem.get(DATA + 0x100000, 98304);
                        io::stdout().write_all(data).unwrap();
                        eprintln!("wall probe: {} instructions", self.insns);
                        return Some(0);
                    }
                    match name.as_str() {
                        "lroundf" => (x.round() as i32) as u32,
                        "setjmp" if self.extended => {
                            job.jump = Some((a[0], Box::new(c.clone()), job.windows.clone()));
                            0
                        }
                        "longjmp" if self.extended => {
                            let (ptr, saved, windows) = job.jump.take().unwrap();
                            job.windows = windows;
                            assert_eq!(ptr, a[0]);
                            *c = *saved;
                            a[1].max(1)
                        }
                        "__extendsfdf2" => {
                            let v = (x as f64).to_bits();
                            c.set_ar(base + 3, (v >> 32) as u32);
                            v as u32
                        }
                        "__truncdfsf2" => {
                            (f64::from_bits(a[0] as u64 | (a[1] as u64) << 32) as f32).to_bits()
                        }
                        "__ltdf2" => {
                            let f =
                                |i: usize| f64::from_bits(a[i] as u64 | (a[i + 1] as u64) << 32);
                            if f(0) < f(2) {
                                u32::MAX
                            } else if f(0) == f(2) {
                                0
                            } else {
                                1
                            }
                        }
                        "__udivdi3" | "__divdi3" => {
                            let lhs = (a[1] as u64) << 32 | a[0] as u64;
                            let rhs = (a[3] as u64) << 32 | a[2] as u64;
                            let result = if name == "__divdi3" {
                                (lhs as i64).wrapping_div(rhs as i64) as u64
                            } else {
                                lhs / rhs
                            };
                            // All IMPORT veneers begin with ENTRY, before the window rotates.
                            c.set_ar(base + 3, (result >> 32) as u32);
                            result as u32
                        }
                        "__divsf3" => (x / y).to_bits(),
                        "powf" => x.powf(y).to_bits(),
                        "sqrtf" => x.sqrt().to_bits(),
                        "atan2f" => x.atan2(y).to_bits(),
                        "sinf" => x.sin().to_bits(),
                        "cosf" => x.cos().to_bits(),
                        "expf" => x.exp().to_bits(),
                        "floorf" => x.floor().to_bits(),
                        _ => {
                            let result = libc::builtin(&mut self.mem, name, &a, c.get_ar(1));
                            if name == "strtod" {
                                c.set_ar(base + 3, (result >> 32) as u32)
                            }
                            result as u32
                        }
                    }
                } else {
                    let slot = (at - GATE) / 8;
                    if self.probe {
                        eprintln!("service {slot} arg={:x}", a[0]);
                        if matches!(slot, 7 | 10)
                            || slot == 33 && self.mem.c_str(ARGS + 48) != "BOING.ELF"
                        {
                            return Some(0);
                        }
                    }
                    match slot {
                        0 if self.extended => self.svc.alloc(a[0]),
                        1 if self.extended => self.svc.realloc(&mut self.mem, a[0], a[1]),
                        2 if self.extended => {
                            self.svc.free(a[0]);
                            0
                        }
                        0 => {
                            let base = self.heap;
                            self.heap = base.checked_add(a[0]).unwrap().next_multiple_of(16);
                            assert!(self.heap < ARGS);
                            base
                        }
                        2 => 0, // scratch arena is released as a unit at unload
                        3 => {
                            if self.probe {
                                eprintln!("log {}", self.mem.c_str(a[0]));
                            }
                            0
                        }
                        4 => self.now,
                        5 => {
                            job.wake = self.now.checked_add(a[0].max(1)).unwrap();
                            0
                        }
                        6 => {
                            assert!(
                                self.uid < 8
                                    && a[2] & 0x3fffffff <= 32768
                                    && self.mem.entry_ok(a[0])
                            );
                            self.uid += 1;
                            let mut t = Task::new(a[0], &[a[1]], self.uid);
                            t.wake = self.now;
                            self.jobs.push(t);
                            0
                        }
                        7 => self.svc.create_mutex(),
                        8 | 9 => {
                            self.svc.lock(a[0], job.id, slot == 8);
                            0
                        }
                        10 => self.svc.create_signal(),
                        11 => {
                            self.give(a[0]);
                            0
                        }
                        12 => {
                            if std::mem::take(self.svc.signal(a[0])) {
                                0
                            } else {
                                if a[1] != 0 {
                                    job.wake = self.now.saturating_add(a[1]);
                                    job.wait = a[0];
                                    job.result = base + 2;
                                }
                                (-5i32) as u32
                            }
                        }
                        13 | 14 if self.extended => self.send(&a),
                        13 => {
                            assert!(
                                job.id == 0
                                    && self.interactive()
                                    && a[0] == 0xf1
                                    && a[2] == 1
                                    && self.reply.is_none()
                            );
                            self.reply = Some([a[0] as u8, self.mem.get(a[1], 1)[0]]);
                            0
                        }
                        15 => {
                            self.rate = self.mem.at(a[0]);
                            assert_eq!(self.rate, 22050);
                            assert_eq!(self.mem.get(a[0] + 4, 1)[0], 2);
                            if self.extended {
                                put(&mut self.audio, self.rate);
                                put(&mut self.audio, 0);
                            }
                            self.pcm = true;
                            self.written = 0;
                            0
                        }
                        16 => {
                            let n = a[1];
                            assert!(self.pcm && n > 0 && n <= 2048 && self.audio.len() < 131072);
                            if self.written == 0 {
                                self.first_write = self.now;
                            }
                            put(&mut self.audio, self.now);
                            put(&mut self.audio, n);
                            self.audio
                                .extend_from_slice(self.mem.get(a[0], n as usize * 8));
                            self.written += n as u64;
                            n
                        }
                        17 => ((self.written * 1000 / self.rate as u64) as u32)
                            .saturating_sub(self.now - self.first_write),
                        18 => {
                            self.written = 0;
                            self.audio.clear();
                            if self.extended && self.pcm {
                                put(&mut self.audio, self.rate);
                                put(&mut self.audio, 0);
                            }
                            0
                        }
                        19 => {
                            self.pcm = false;
                            0
                        }
                        33 => {
                            self.opened = true;
                            0
                        }
                        34 => {
                            assert!(
                                self.opened
                                    && a[2] > 0
                                    && a[2]
                                        <= if self.extended {
                                            16000
                                        } else if self.interactive() {
                                            4096
                                        } else {
                                            1024
                                        }
                                    && self.ft.len() < 512 * 1024
                            );
                            let len = a[2] * 4;
                            let chunk = self.mem.get(a[1], len as usize);
                            if a[0] == SWAP {
                                assert_eq!(chunk, &[2, 0, 0, 0]);
                                let scan = (self.now as u64 * 64000 + 1344) / (1344 * 806) + 1;
                                self.swap_until =
                                    ((scan * 1344 * 806 - 1344).div_ceil(64000)) as u32;
                            }
                            put(&mut self.ft, self.now);
                            put(&mut self.ft, a[0]);
                            put(&mut self.ft, len);
                            self.ft.extend_from_slice(chunk);
                            0
                        }
                        35 => {
                            assert!(self.opened);
                            let value = if self.interactive() {
                                self.ft_read(a[0])
                            } else {
                                assert_eq!(a[0], SWAP);
                                if self.now < self.swap_until {
                                    2
                                } else {
                                    0
                                }
                            };
                            self.mem.put(a[1], value);
                            0
                        }
                        37 => {
                            self.opened = false;
                            0
                        }
                        60 => {
                            assert!(a[0] <= a[1] && a[1] <= 255);
                            self.svc.media = Some((a[0] as u8, a[1] as u8));
                            0
                        }
                        77 => 0, // No USB device is attached.
                        _ => panic!("unavailable ABI service {slot}"),
                    }
                };
                c.return_from_stub(&mut self.mem, val);
                self.insns += 1;
                if job.wake > self.now {
                    return None;
                }
            } else {
                let (n, trap) = c.run(&mut self.mem, 512);
                if let Some(xtensa_lx7::Trap::Exception(code)) = trap {
                    if window_trap(c, &mut job.windows, code) {
                        self.insns += n as u64 + 1;
                        continue;
                    }
                }
                if let Some(t) = trap {
                    panic!(
                        "pc={at:x} trap {t:?}, epc={:x} va={:x}",
                        c.epc[1], c.excvaddr
                    )
                }
                assert!(n > 0);
                self.insns += n as u64;
            }
        }
        panic!("instruction limit {}", job.id)
    }
    fn init(&mut self) -> Vec<u8> {
        let mut main = Task::new(self.mem.entry, &[3, ARGS], 0);
        assert_eq!(self.run(&mut main, 1000000), Some(1));
        let p = self.mem.at(ARGS + 24);
        assert!(self.mem.at(p) >> 16 == 1 && self.mem.at(p) & 65535 >= 36);
        let name = self.mem.c_str(self.mem.at(p + 8));
        let version = self.mem.c_str(self.mem.at(p + 12));
        let id = format!("{name}\0{version}\0").into_bytes();
        assert!(id.len() <= 80);
        let start = self.mem.at(p + 20);
        self.stop = self.mem.at(p + 24);
        let commands = self.mem.at(p + 16) & 65535;
        self.extended = commands == 0x7770;
        if self.extended || commands == 0xe0e0 {
            self.command = self.mem.at(p + 28);
            assert!(self.mem.entry_ok(self.command));
        }
        if self.probe {
            eprintln!(
                "desc {name} {version} abi 1.{} commands {:04x}",
                self.mem.at(p + 4) & 65535,
                self.mem.at(p + 16) & 65535
            );
        }
        assert!(self.mem.entry_ok(start) && self.mem.entry_ok(self.stop));
        let mut task = Task::new(start, &[TABLE], 0);
        assert_eq!(self.run(&mut task, 1000000), Some(0));
        id
    }
    fn advance(&mut self, target: u32) {
        let ceiling = self.insns
            + if self.extended {
                24_000_000
            } else if self.now == 0 {
                60_000_000
            } else {
                4_000_000
            };
        while let Some((i, _)) = self
            .jobs
            .iter()
            .enumerate()
            .min_by_key(|(_, j)| (j.wake, j.id))
        {
            if self.jobs[i].wake > target {
                break;
            }
            let mut job = self.jobs.remove(i);
            job.wait = 0;
            self.now = job.wake;
            assert!(self.insns < ceiling);
            if self.run(&mut job, ceiling - self.insns).is_none() {
                self.jobs.push(job);
            }
            if self.probe && self.observed {
                return;
            }
        }
        self.now = target;
    }
    fn emit(&mut self, out: &mut impl Write) {
        if self.extended {
            assert!(self.svc.unlocked());
        } else if self.interactive() {
            assert!(
                !self.pcm
                    && self.audio.is_empty()
                    && self.jobs.len() == 1
                    && (self.opened || self.now == 0)
            );
        } else {
            assert!(self.opened && self.pcm && self.jobs.len() == 2);
        }
        out.write_all(&(self.ft.len() as u32).to_le_bytes())
            .unwrap();
        out.write_all(&(self.audio.len() as u32).to_le_bytes())
            .unwrap();
        out.write_all(&self.ft).unwrap();
        out.write_all(&self.audio).unwrap();
        if self.extended {
            self.svc.flush(out)
        }
        out.flush().unwrap();
        self.ft.clear();
        self.audio.clear();
    }
    fn end(&mut self) {
        self.stopping = true;
        let mut stop = Task::new(self.stop, &[], 0);
        stop.wake = self.now;
        self.jobs.push(stop);
        self.advance(self.now + 500);
        if self.extended {
            assert!(self.jobs.is_empty());
        } else {
            assert!(self.jobs.is_empty() && !self.opened && !self.pcm);
        }
    }
}
fn main() {
    let probe = std::env::args().nth(1).as_deref() == Some("--probe");
    let mut input = io::stdin();
    let mut header = [0u8; 16];
    // .NET Framework may prepend a UTF-8 BOM to the redirected stream.
    // These three low bytes cannot start a permitted image length (<=2 MiB).
    input.read_exact(&mut header[..3]).unwrap();
    let offset = if header[..3] == [0xef, 0xbb, 0xbf] {
        0
    } else {
        3
    };
    input.read_exact(&mut header[offset..]).unwrap();
    let n = u32::from_le_bytes(header[..4].try_into().unwrap()) as usize;
    assert!((52..=2 * 1024 * 1024).contains(&n));
    let filename = std::str::from_utf8(&header[4..])
        .unwrap()
        .trim_end_matches('\0');
    let mut image = vec![0; n];
    input.read_exact(&mut image).unwrap();
    let mut app = App::new(Ram::load(&image, filename), probe);
    let id = app.init();
    if probe {
        app.advance(0);
        return;
    }
    let mut out = io::stdout();
    if !app.interactive() {
        app.advance(0);
    }
    out.write_all(&(id.len() as u32).to_le_bytes()).unwrap();
    out.write_all(&id).unwrap();
    app.emit(&mut out);
    let mut cmd = [0u8; 1];
    while input.read_exact(&mut cmd).is_ok() {
        match cmd[0] {
            0 => {
                app.end();
                out.write_all(b"STOP").unwrap();
                out.flush().unwrap();
                break;
            }
            1 => {
                app.advance(app.now + 20);
                app.emit(&mut out);
            }
            2 => {
                let mut packet = [0u8; 3];
                input.read_exact(&mut packet).unwrap();
                out.write_all(&app.dispatch(&packet)).unwrap();
                out.flush().unwrap();
            }
            3 => app.packet(&mut input, &mut out),
            _ => panic!("unexpected request"),
        }
    }
}
