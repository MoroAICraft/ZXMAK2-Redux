//! Bounded guest services. No host files, sockets or pointers in the ABI.
use super::*;
use std::collections::BTreeMap;
#[derive(Default)]
pub struct Services {
    blocks: BTreeMap<u32, u32>,
    signals: Vec<bool>,
    locks: Vec<Option<u32>>,
    callback: Option<Task>,
    pub media: Option<(u8, u8)>,
    pub records: Vec<u8>,
}
impl Services {
    pub fn alloc(&mut self, n: u32) -> u32 {
        if n > CAPACITY || self.blocks.len() >= 65536 {
            return 0;
        }
        let n = n.max(1).next_multiple_of(16);
        let mut p = EXTERNAL;
        for (&q, &size) in &self.blocks {
            if q >= p + n {
                break;
            }
            p = q + size;
        }
        if p + n > EXTERNAL + CAPACITY {
            return 0;
        }
        self.blocks.insert(p, n);
        p
    }
    pub fn free(&mut self, p: u32) {
        if p != 0 {
            assert!(self.blocks.remove(&p).is_some(), "invalid free {p:x}");
        }
    }
    pub fn realloc(&mut self, mem: &mut Ram, p: u32, n: u32) -> u32 {
        if p == 0 {
            return self.alloc(n);
        }
        if n == 0 {
            self.free(p);
            return 0;
        }
        let size = self.blocks[&p];
        if n <= size {
            return p;
        }
        let q = self.alloc(n);
        if q != 0 {
            mem.move_bytes(q, p, size as usize);
            self.free(p)
        }
        q
    }
    pub fn create_mutex(&mut self) -> u32 {
        assert!(self.locks.len() < 32);
        self.locks.push(None);
        ARGS + 0x800 + 4 * self.locks.len() as u32
    }
    pub fn lock(&mut self, p: u32, job: u32, take: bool) {
        let i = ((p - ARGS - 0x804) / 4) as usize;
        assert_eq!(p % 4, 0);
        let owner = &mut self.locks[i];
        if take {
            assert!(owner.replace(job).is_none(), "mutex contention");
        } else {
            assert_eq!(owner.take(), Some(job));
        }
    }
    pub fn unlocked(&self) -> bool {
        self.locks.iter().all(Option::is_none)
    }
    pub fn create_signal(&mut self) -> u32 {
        assert!(self.signals.len() < 32);
        self.signals.push(false);
        ARGS + 0x900 + 4 * self.signals.len() as u32
    }
    pub fn signal(&mut self, p: u32) -> &mut bool {
        assert_eq!(p % 4, 0);
        &mut self.signals[((p - ARGS - 0x904) / 4) as usize]
    }
    pub fn flush(&mut self, out: &mut impl Write) {
        out.write_all(&(self.records.len() as u32).to_le_bytes())
            .unwrap();
        out.write_all(&self.records).unwrap();
        self.records.clear();
    }
}
impl App {
    // Reuse the callback's CPU and decoded instructions only within one
    // immutable ELF. Start with a clean window, register file and caller SP.
    pub fn callback(&mut self, cmd: u8, data: u32, n: u32) -> bool {
        assert!(self.interactive() && self.svc.unlocked());
        let mut task = self
            .svc
            .callback
            .take()
            .unwrap_or_else(|| Task::new(self.command, &[], 0));
        let c = &mut task.cpu;
        c.pc = CALL;
        c.ps = 0x4000f;
        c.windowbase = 0;
        c.windowstart = 1;
        c.cpenable = 1;
        c.ar.fill(0);
        c.lcount = 0;
        c.lbeg = 0;
        c.lend = 0;
        c.br = 0;
        c.sar = 0;
        c.waiting = false;
        c.set_ar(1, ARGS + 0xe000);
        c.set_ar(8, self.command);
        c.set_ar(10, cmd as u32);
        c.set_ar(11, data);
        c.set_ar(12, n);
        let result = self.run(&mut task, 200_000).expect("blocked callback");
        assert!(task.windows.is_empty());
        assert!(self.svc.unlocked());
        self.svc.callback = Some(task);
        result == 0
    }
    pub fn packet(&mut self, input: &mut impl Read, out: &mut impl Write) {
        let mut header = [0; 3];
        input.read_exact(&mut header).unwrap();
        let cmd = header[0];
        let n = u16::from_le_bytes([header[1], header[2]]);
        assert!(self.extended && (0x70..=0x77).contains(&cmd) && n <= 8200);
        if n > 1024 {
            assert!(self
                .svc
                .media
                .is_some_and(|(lo, hi)| cmd >= lo && cmd <= hi))
        }
        let p = ARGS + 0x50000;
        input.read_exact(self.mem.out(p, n as usize)).unwrap();
        if !self.callback(cmd, p, n as u32) {
            self.svc.records.clear();
        }
        self.svc.flush(out);
        out.flush().unwrap()
    }
    pub fn send(&mut self, a: &[u32; 6]) -> u32 {
        assert!(a[0] <= 255 && a[2] <= 255);
        let buf = &mut self.svc.records;
        if buf.len() + 3 + a[2] as usize > 4096 {
            return u32::MAX;
        }
        buf.push(a[0] as u8);
        buf.extend_from_slice(&(a[2] as u16).to_le_bytes());
        if a[2] > 0 {
            buf.extend_from_slice(self.mem.get(a[1], a[2] as usize));
        }
        0
    }
    pub fn give(&mut self, p: u32) {
        let signal = self.svc.signal(p);
        if let Some(t) = self
            .jobs
            .iter_mut()
            .find(|t| t.wait == p && t.wake > self.now)
        {
            t.wake = self.now;
            t.wait = 0;
            t.cpu.set_ar(t.result, 0);
        } else {
            *signal = true
        }
    }
}
