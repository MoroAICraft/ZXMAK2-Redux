//! Byte-oriented SDK imports for the windowed Xtensa ABI. All addresses are
//! emulated. Never forward a guest format or va_list to a native C library.
use crate::memory::Ram;

const MAX_STRING: usize = 65536;
const MAX_FORMAT: usize = 4096;
const MAX_FIELD: usize = 4096;
const MAX_OUTPUT: usize = 65536;

fn byte(mem: &Ram, p: u32, i: usize) -> u8 {
    mem.get(p.checked_add(i as u32).unwrap(), 1)[0]
}

// strncmp, strncpy and precision-limited %s need not have a terminating NUL.
fn bytes(mem: &Ram, p: u32, limit: usize) -> &[u8] {
    if limit == 0 {
        return &[];
    }
    for i in 0..limit.min(MAX_STRING) {
        if byte(mem, p, i) == 0 {
            return mem.get(p, i);
        }
    }
    assert!(limit <= MAX_STRING, "unterminated guest string");
    mem.get(p, limit)
}

fn cmp(mem: &Ram, left: u32, right: u32, limit: usize, fold: bool) -> u32 {
    for i in 0..limit.min(MAX_STRING) {
        let a = byte(mem, left, i);
        let b = byte(mem, right, i);
        if a != b {
            let (x, y) = if fold {
                (a.to_ascii_lowercase(), b.to_ascii_lowercase())
            } else {
                (a, b)
            };
            if x != y {
                return (x as u32).wrapping_sub(y as u32);
            }
        }
        if a == 0 {
            return 0;
        }
    }
    assert!(limit <= MAX_STRING, "unterminated guest comparison");
    0
}

fn find(haystack: &[u8], needle: &[u8]) -> Option<usize> {
    if needle.is_empty() {
        return Some(0);
    }
    if let (Ok(h), Ok(n)) = (std::str::from_utf8(haystack), std::str::from_utf8(needle)) {
        return h.find(n);
    }
    // Linear even for a repeated non-UTF8 byte sequence.
    let mut prefix = vec![0; needle.len()];
    let advance = |mut j: usize, c: u8, prefix: &[usize]| {
        while j > 0 && c != needle[j] {
            j = prefix[j - 1];
        }
        j + (c == needle[j]) as usize
    };
    for i in 1..needle.len() {
        prefix[i] = advance(prefix[i - 1], needle[i], &prefix);
    }
    let mut j = 0;
    for (i, &c) in haystack.iter().enumerate() {
        j = advance(j, c, &prefix);
        if j == needle.len() {
            return Some(i + 1 - j);
        }
    }
    None
}

fn start(s: &[u8]) -> (usize, bool) {
    let i = s
        .iter()
        .take_while(|&&b| b == b' ' || (9..=13).contains(&b))
        .count();
    let neg = s.get(i) == Some(&b'-');
    (i + (neg || s.get(i) == Some(&b'+')) as usize, neg)
}

fn integer(s: &[u8], mut base: u32) -> (u32, usize) {
    if base != 0 && !(2..=36).contains(&base) {
        return (0, 0);
    }
    let (mut i, neg) = start(s);
    if (base == 0 || base == 16)
        && s[i..]
            .get(..2)
            .is_some_and(|p| p.eq_ignore_ascii_case(b"0x"))
        && s.get(i + 2).is_some_and(u8::is_ascii_hexdigit)
    {
        base = 16;
        i += 2;
    } else if base == 0 {
        base = if s.get(i) == Some(&b'0') { 8 } else { 10 };
    }
    let digits = i;
    let limit = i32::MAX as u32 + neg as u32;
    let mut v = 0u32;
    while let Some(d) = s.get(i).and_then(|&ch| (ch as char).to_digit(base)) {
        v = v.saturating_mul(base).saturating_add(d).min(limit);
        i += 1;
    }
    if i == digits {
        return (0, 0);
    }
    (if neg { v.wrapping_neg() } else { v }, i)
}

// The SDK configuration reader uses C-locale decimal numbers.
fn decimal(s: &[u8]) -> (u64, usize) {
    let (mut i, neg) = start(s);
    for (name, value) in [
        ("infinity", f64::INFINITY),
        ("inf", f64::INFINITY),
        ("nan", f64::NAN),
    ] {
        if s[i..]
            .get(..name.len())
            .is_some_and(|p| p.eq_ignore_ascii_case(name.as_bytes()))
        {
            return ((if neg { -value } else { value }).to_bits(), i + name.len());
        }
    }
    let first = i;
    let digits = |i: &mut usize| {
        while s.get(*i).is_some_and(u8::is_ascii_digit) {
            *i += 1;
        }
    };
    digits(&mut i);
    let dot = s.get(i) == Some(&b'.');
    if dot {
        i += 1;
        digits(&mut i);
    }
    if i == first + dot as usize {
        return (0, 0);
    }
    if matches!(s.get(i), Some(b'e' | b'E')) {
        let exponent = i;
        i += 1;
        if matches!(s.get(i), Some(b'+' | b'-')) {
            i += 1;
        }
        let from = i;
        digits(&mut i);
        if i == from {
            i = exponent;
        }
    }
    if i - first > MAX_FIELD {
        return (0, 0);
    }
    match std::str::from_utf8(&s[first..i]).unwrap().parse::<f64>() {
        Ok(v) => ((if neg { -v } else { v }).to_bits(), i),
        Err(_) => (0, 0),
    }
}

// With vsnprintf, va_list arrives by value in the final three arguments:
// stack base (caller SP - 32), register save area, byte offset. With direct
// snprintf the final three registers carry the first three unnamed words.
struct Args<'a> {
    mem: &'a Ram,
    regs: &'a [u32; 6],
    sp: u32,
    va: bool,
    offset: u32,
}
impl Args<'_> {
    fn next(&mut self) -> Option<u32> {
        if self.offset >= MAX_FORMAT as u32 || self.offset % 4 != 0 {
            return None;
        }
        let off = self.offset;
        if off < 24 {
            self.offset += 4;
            if self.va {
                Some(self.mem.at(self.regs[4].checked_add(off)?))
            } else {
                Some(self.regs[(off / 4) as usize])
            }
        } else {
            let at = off.max(32);
            self.offset = at + 4;
            let p = if self.va {
                self.regs[3].checked_add(at)?
            } else {
                self.sp.checked_add(at - 32)?
            };
            Some(self.mem.at(p))
        }
    }
    fn double(&mut self) -> Option<f64> {
        self.offset = self.offset.checked_add(7)? & !7;
        let lo = self.next()? as u64;
        Some(f64::from_bits(lo | ((self.next()? as u64) << 32)))
    }
}

fn width(fmt: &[u8], i: &mut usize) -> Option<usize> {
    let mut n = 0;
    while let Some(&v) = fmt.get(*i) {
        if !v.is_ascii_digit() {
            break;
        }
        n = n * 10 + (v - b'0') as usize;
        if n > MAX_FIELD {
            return None;
        }
        *i += 1;
    }
    Some(n)
}

// Only the conversions used by the guest. No %n or host pointers.
fn format_bytes(args: &mut Args<'_>) -> Option<Vec<u8>> {
    let fmt = bytes(args.mem, args.regs[2], usize::MAX);
    if fmt.len() > MAX_FORMAT {
        return None;
    }
    let mut out = Vec::new();
    let mut i = 0;
    while i < fmt.len() {
        let c = fmt[i];
        i += 1;
        if c != b'%' || fmt.get(i) == Some(&b'%') {
            if out.len() == MAX_OUTPUT {
                return None;
            }
            out.push(c);
            i += (c == b'%') as usize;
            continue;
        }
        let zero = fmt.get(i) == Some(&b'0');
        let w = width(fmt, &mut i)?;
        let precision = if fmt.get(i) == Some(&b'.') {
            i += 1;
            Some(width(fmt, &mut i)?)
        } else {
            None
        };
        let spec = *fmt.get(i)?;
        i += 1;
        let mut sign = false;
        let mut prefix = false;
        let mut number = false;
        let mut digits = 0;
        let text: Vec<u8> = match spec {
            b's' => {
                let p = args.next()?;
                let max = precision.unwrap_or(usize::MAX);
                if p == 0 {
                    b"(null)"[..6.min(max)].to_vec()
                } else {
                    bytes(args.mem, p, max).to_vec()
                }
            }
            b'c' => vec![args.next()? as u8],
            b'f' => {
                let v = args.double()?;
                let n = precision.unwrap_or(6);
                if n > 64 {
                    return None;
                }
                sign = v.is_sign_negative();
                number = true;
                format!("{:.*}", n, v.abs())
                    .to_ascii_lowercase()
                    .into_bytes()
            }
            b'd' | b'i' | b'o' | b'u' | b'x' | b'X' | b'p' => {
                number = true;
                let v = args.next()?;
                let s = match spec {
                    b'd' | b'i' => {
                        sign = (v as i32) < 0;
                        (v as i32).unsigned_abs().to_string()
                    }
                    b'o' => format!("{v:o}"),
                    b'x' => format!("{v:x}"),
                    b'X' => format!("{v:X}"),
                    b'p' => {
                        prefix = true;
                        format!("{v:x}")
                    }
                    _ => v.to_string(),
                };
                digits = precision.unwrap_or(0);
                if v == 0 && precision == Some(0) {
                    Vec::new()
                } else {
                    s.into_bytes()
                }
            }
            _ => return None,
        };
        let n = text.len().max(digits) + sign as usize + 2 * prefix as usize;
        if out.len() + w.max(n) > MAX_OUTPUT {
            return None;
        }
        let pad = w.saturating_sub(n);
        let zero_pad = number && zero && (precision.is_none() || spec == b'f');
        if !zero_pad {
            out.resize(out.len() + pad, b' ');
        }
        if sign {
            out.push(b'-');
        }
        if prefix {
            out.extend(b"0x");
        }
        if zero_pad {
            out.resize(out.len() + pad, b'0');
        }
        out.resize(out.len() + digits.saturating_sub(text.len()), b'0');
        out.extend(text);
    }
    Some(out)
}

fn snprintf(mem: &mut Ram, regs: &[u32; 6], sp: u32, va: bool) -> u32 {
    let result = format_bytes(&mut Args {
        mem,
        regs,
        sp,
        va,
        offset: if va { regs[5] } else { 12 },
    });
    if regs[1] > 0 {
        let text = result.as_deref().unwrap_or_default();
        let n = text.len().min(regs[1] as usize - 1);
        let out = mem.out(regs[0], n + 1);
        out[..n].copy_from_slice(&text[..n]);
        out[n] = 0;
    }
    result.map_or(u32::MAX, |v| v.len() as u32)
}

pub fn builtin(mem: &mut Ram, name: &str, a: &[u32; 6], sp: u32) -> u64 {
    let (p, q, n) = (a[0], a[1], a[2] as usize);
    let result = match name {
        "memset" => {
            if n > 0 {
                mem.out(p, n).fill(q as u8);
            }
            p
        }
        "memcpy" | "memmove" => {
            if n > 0 && p != q {
                mem.move_bytes(p, q, n);
            }
            p
        }
        "memcmp" if n == 0 => 0,
        "memcmp" => mem
            .get(p, n)
            .iter()
            .zip(mem.get(q, n))
            .find_map(|(&x, &y)| (x != y).then(|| (x as u32).wrapping_sub(y as u32)))
            .unwrap_or(0),
        "strlen" => bytes(mem, p, usize::MAX).len() as u32,
        "strcpy" | "strncpy" => {
            let limited = name == "strncpy";
            let src = bytes(mem, q, if limited { n } else { usize::MAX }).to_vec();
            let count = if limited { n } else { src.len() + 1 };
            if count > 0 {
                let out = mem.out(p, count);
                out[..src.len()].copy_from_slice(&src);
                out[src.len()..].fill(0);
            }
            p
        }
        "strcmp" | "strcasecmp" => cmp(mem, p, q, usize::MAX, name == "strcasecmp"),
        "strncmp" | "strncasecmp" => cmp(mem, p, q, n, name == "strncasecmp"),
        "strrchr" => {
            let s = bytes(mem, p, usize::MAX);
            let at = if q as u8 == 0 {
                Some(s.len())
            } else {
                s.iter().rposition(|&x| x == q as u8)
            };
            at.map_or(0, |i| p + i as u32)
        }
        "strstr" => {
            find(bytes(mem, p, usize::MAX), bytes(mem, q, usize::MAX)).map_or(0, |i| p + i as u32)
        }
        "atoi" => integer(bytes(mem, p, usize::MAX), 10).0,
        "strtol" => {
            let (v, i) = integer(bytes(mem, p, usize::MAX), a[2]);
            if q != 0 {
                mem.put(q, p + i as u32);
            }
            v
        }
        "strtod" => {
            let (v, i) = decimal(bytes(mem, p, usize::MAX));
            if q != 0 {
                mem.put(q, p + i as u32);
            }
            return v;
        }
        "snprintf" | "vsnprintf" => snprintf(mem, a, sp, name == "vsnprintf"),
        _ => panic!("unsupported libc import {name}"),
    };
    result as u64
}
