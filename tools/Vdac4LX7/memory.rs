//! ELF32 Xtensa region loader. Host code and guest addresses never alias.
use std::ops::Range;
use xtensa_lx7::{Bus, Fault};
pub const EXTERNAL: u32 = 0x3c000000;
pub const CAPACITY: u32 = 8 * 1024 * 1024;
pub const DATA: u32 = 0x3fc80000;
pub const CODE: u32 = 0x40378000;
pub const ARGS: u32 = 0x3fdb0000;
pub const TABLE: u32 = ARGS + 0x100;
pub const CALL: u32 = 0x40370100;
pub const GATE: u32 = CALL + 0x100;
pub const IMPORT: u32 = CALL + 0x600;
const END: u32 = ARGS + 0x60000;

pub struct Ram {
    data: Vec<u8>,
    external: Vec<u8>,
    code: Vec<u8>,
    text: Range<u32>,
    pub imports: Vec<String>,
    pub entry: u32,
}
fn u16at(b: &[u8], i: usize) -> usize {
    u16::from_le_bytes(b[i..i + 2].try_into().unwrap()) as usize
}
fn word(b: &[u8], i: usize) -> u32 {
    u32::from_le_bytes(b[i..i + 4].try_into().unwrap())
}
fn string(b: &[u8], i: usize) -> &str {
    let s = &b[i..b.len().min(i + 128)];
    std::str::from_utf8(&s[..s.iter().position(|v| *v == 0).expect("unterminated")]).unwrap()
}
struct Section {
    kind: u32,
    addr: u32,
    offset: usize,
    len: u32,
    link: usize,
    stride: u32,
    name: String,
}
impl Section {
    fn bytes<'a>(&self, b: &'a [u8]) -> &'a [u8] {
        &b[self.offset..self.offset + self.len as usize]
    }
    fn base(&self) -> u32 {
        if self.name == ".text" {
            CODE
        } else {
            DATA
        }
    }
    fn loaded(&self) -> bool {
        matches!(
            self.name.as_str(),
            ".text" | ".data" | ".rodata" | ".data.rel.ro" | ".got" | ".bss"
        )
    }
    fn range(&self) -> Range<u32> {
        self.addr..self.addr.checked_add(self.len).unwrap()
    }
}
impl Ram {
    pub fn load(b: &[u8], file: &str) -> Self {
        assert!((52..=2 * 1024 * 1024).contains(&b.len()) && b.starts_with(b"\x7fELF\x01\x01\x01"));
        assert_eq!(
            (u16at(b, 16), u16at(b, 18), word(b, 20), u16at(b, 46)),
            (3, 94, 1, 40)
        );
        let n = u16at(b, 48);
        assert!((1..=512).contains(&n));
        let header = |i: usize| {
            assert!(i < n);
            let pos = word(b, 32) as usize + 40 * i;
            &b[pos..pos + 40]
        };
        let names = header(u16at(b, 50));
        let off = word(names, 16) as usize;
        let names = &b[off..off + word(names, 20) as usize];
        let sections: Vec<_> = (0..n)
            .map(|i| {
                let h = header(i);
                Section {
                    kind: word(h, 4),
                    addr: word(h, 12),
                    offset: word(h, 16) as usize,
                    len: word(h, 20),
                    link: word(h, 24) as usize,
                    stride: word(h, 36),
                    name: string(names, word(h, 0) as usize).into(),
                }
            })
            .collect();
        let mut m = Self {
            data: vec![0; (END - DATA) as usize],
            external: if file == "DOOM.ELF" {
                vec![0; CAPACITY as usize]
            } else {
                vec![]
            },
            code: vec![0; (CODE - CALL + 0x60004) as usize],
            text: 0..0,
            imports: vec![],
            entry: CODE.checked_add(word(b, 24)).unwrap(),
        };
        let mut mapped: Vec<Range<u32>> = vec![];
        for s in sections.iter().filter(|s| s.loaded() && s.len != 0) {
            let span = s.range();
            assert!(span.end <= if s.base() == CODE { 0x60000 } else { 0x100000 });
            assert!(mapped
                .iter()
                .all(|other| span.start >= other.end || span.end <= other.start));
            mapped.push(span);
            if s.base() == CODE {
                assert!(m.text.is_empty());
                m.text = CODE + s.addr..CODE + s.range().end;
            }
            if s.kind == 1 {
                m.init(s.base() + s.addr, s.bytes(b));
            } else {
                assert!(s.kind == 8 && s.name == ".bss");
            }
        }
        assert!(m.text.contains(&m.entry));
        let region = |p: u32| {
            sections
                .iter()
                .find(|s| s.loaded() && s.range().contains(&p))
                .unwrap()
        };
        let ptr = |p: u32| region(p).base() + p;
        for r in sections.iter().filter(|s| s.kind == 4) {
            assert!(r.stride == 12 && r.len % 12 == 0 && r.len <= 1024 * 1024);
            let sym = &sections[r.link];
            assert!(sym.kind == 11 && sym.stride == 16);
            let strings = sections[sym.link].bytes(b);
            for item in r.bytes(b).chunks_exact(12) {
                let dst = word(item, 0);
                let owner = region(dst);
                assert!(owner.range().end - dst >= 4);
                let kind = item[4];
                let index = (word(item, 4) >> 8) as usize;
                let addend = word(item, 8);
                // No lazy binding. The two RTLD pseudo relocations normally
                // point at the runtime resolver. All slots are eager here.
                if kind == 2 {
                    assert!(index == 0 && (1..=2).contains(&addend));
                    continue;
                }
                assert_eq!(addend, 0);
                let value = match kind {
                    5 => ptr(word(owner.bytes(b), (dst - owner.addr) as usize)),
                    3 | 4 => {
                        let row = &sym.bytes(b)[index * 16..index * 16 + 16];
                        if u16at(row, 14) != 0 {
                            ptr(word(row, 4))
                        } else {
                            assert!(m.imports.len() < 128);
                            let name = string(strings, word(row, 0) as usize);
                            let stub = IMPORT + m.imports.len() as u32 * 8;
                            m.imports.push(name.into());
                            m.init(stub, &[0x36, 0x41, 0, 0x1d, 0xf0]);
                            stub
                        }
                    }
                    _ => panic!("unsupported relocation {kind}"),
                };
                m.init(ptr(dst), &value.to_le_bytes());
            }
        }
        m.init(CALL, &[0xe0, 8, 0]); // callx8 a8
        m.put(ARGS, ARGS + 48);
        m.put(ARGS + 4, TABLE);
        m.put(ARGS + 8, ARGS + 24);
        assert!(file.len() <= 12);
        m.init(ARGS + 48, file.as_bytes());
        m.init(TABLE, &[92, 1, 1, 0, 23, 0]);
        m.put(TABLE + 8, ARGS + 0x300);
        m.init(ARGS + 0x300, b"vdac4-0.1.203\0");
        for i in 0..84 {
            m.put(TABLE + 12 + i * 4, GATE + i * 8);
            m.init(GATE + i * 8, &[0x36, 0x41, 0, 0x1d, 0xf0]);
        }
        m
    }
    fn init(&mut self, a: u32, b: &[u8]) {
        if a >= CALL {
            let k = (a - CALL) as usize;
            self.code[k..k + b.len()].copy_from_slice(b);
        } else {
            self.out(a, b.len()).copy_from_slice(b);
        }
    }
    pub fn entry_ok(&self, pc: u32) -> bool {
        self.text.contains(&pc)
    }
    pub fn get(&self, a: u32, n: usize) -> &[u8] {
        let (b, k) = if a >= CALL {
            (&self.code, a - CALL)
        } else if a < DATA {
            (&self.external, a.checked_sub(EXTERNAL).unwrap())
        } else {
            (&self.data, a.checked_sub(DATA).unwrap())
        };
        &b[k as usize..k as usize + n]
    }
    pub fn c_str(&self, a: u32) -> &str {
        string(self.get(a, 128), 0)
    }
    pub fn out(&mut self, a: u32, n: usize) -> &mut [u8] {
        if a < DATA {
            let k = a.checked_sub(EXTERNAL).unwrap() as usize;
            return &mut self.external[k..k + n];
        }
        let k = a.checked_sub(DATA).unwrap() as usize;
        &mut self.data[k..k + n]
    }
    // A block move stays within emulated memory. No temporary allocation,
    // even for overlapping ranges or a DMA buffer sourced from another bank.
    pub fn move_bytes(&mut self, dst: u32, src: u32, n: usize) {
        if n == 0 {
            return;
        }
        let (target, off) = if dst >= DATA {
            (&mut self.data, (dst - DATA) as usize)
        } else {
            (
                &mut self.external,
                dst.checked_sub(EXTERNAL).unwrap() as usize,
            )
        };
        if src >= CALL {
            let i = (src - CALL) as usize;
            target[off..off + n].copy_from_slice(&self.code[i..i + n]);
        } else if (dst >= DATA) == (src >= DATA) {
            let i = src
                .checked_sub(if dst >= DATA { DATA } else { EXTERNAL })
                .unwrap() as usize;
            target.copy_within(i..i + n, off);
        } else if dst >= DATA {
            let i = src.checked_sub(EXTERNAL).unwrap() as usize;
            self.data[off..off + n].copy_from_slice(&self.external[i..i + n]);
        } else {
            let i = (src - DATA) as usize;
            self.external[off..off + n].copy_from_slice(&self.data[i..i + n]);
        }
    }
    pub fn put(&mut self, a: u32, v: u32) {
        self.out(a, 4).copy_from_slice(&v.to_le_bytes())
    }
    pub fn at(&self, a: u32) -> u32 {
        word(self.get(a, 4), 0)
    }
}
macro_rules! access {
    ($r:ident,$w:ident,$ty:ty,$n:literal) => {
        #[inline]
        fn $r(&mut self, a: u32) -> Result<$ty, Fault> {
            let (bytes, k) = if a >= CALL {
                (&self.code, a - CALL)
            } else if a < DATA {
                (&self.external, a.wrapping_sub(EXTERNAL))
            } else {
                (&self.data, a.wrapping_sub(DATA))
            };
            let k = k as usize;
            Ok(<$ty>::from_le_bytes(
                bytes
                    .get(k..k + $n)
                    .ok_or(Fault::Unmapped)?
                    .try_into()
                    .unwrap(),
            ))
        }
        #[inline]
        fn $w(&mut self, a: u32, v: $ty) -> Result<(), Fault> {
            let (bytes, k) = if a < DATA {
                (&mut self.external, a.wrapping_sub(EXTERNAL))
            } else {
                (&mut self.data, a - DATA)
            };
            let k = k as usize;
            bytes
                .get_mut(k..k + $n)
                .ok_or(Fault::Prohibited)?
                .copy_from_slice(&v.to_le_bytes());
            Ok(())
        }
    };
}
impl Bus for Ram {
    access!(read8, write8, u8, 1);
    access!(read16, write16, u16, 2);
    access!(read32, write32, u32, 4);
    fn fetch(&mut self, pc: u32) -> Result<[u8; 4], Fault> {
        if !self.text.contains(&pc) && !(CALL..IMPORT + 1024).contains(&pc) {
            return Err(Fault::Prohibited);
        }
        let i = (pc - CALL) as usize;
        Ok(self.code[i..i + 4].try_into().unwrap())
    }
    fn note_code_page(&mut self, _: u32) {}
    fn page_versions(&self) -> &[u32] {
        &[1]
    } // immutable code
}
