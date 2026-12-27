# Lists calls and referenced strings in an ARM (A32) ELF, in address order. Read-only, no libraries.
# usage: python -I armcalls.py <elf>
import struct, sys

data = open(sys.argv[1], 'rb').read()
shoff = struct.unpack_from('<I', data, 32)[0]
shentsize, shnum, shstrndx = struct.unpack_from('<HHH', data, 46)
secs = [struct.unpack_from('<10I', data, shoff + i * shentsize) for i in range(shnum)]
names_off = secs[shstrndx][4]
def cstr(off):
    return data[off:data.index(b'\0', off)].decode('utf-8', 'replace')
sec = {cstr(names_off + s[0]): s for s in secs}

def offset(addr):
    for s in secs:
        if s[3] and s[1] != 8 and s[3] <= addr < s[3] + s[5]:
            return s[4] + addr - s[3]
    return None

dynsym, dynstr = sec['.dynsym'], sec['.dynstr']
def symbol(i):
    name, value = struct.unpack_from('<II', data, dynsym[4] + i * 16)
    return cstr(dynstr[4] + name), value

# GOT slot -> imported name
got = {}
rel = sec['.rel.plt']
for i in range(rel[5] // 8):
    where, info = struct.unpack_from('<II', data, rel[4] + i * 8)
    got[where] = symbol(info >> 8)[0]
copies = {}
for i in range(dynsym[5] // 16):
    name, value = symbol(i)
    if value:
        copies[value] = name

def imm(ins):
    value, rot = ins & 0xFF, (ins >> 8 & 0xF) * 2
    return ((value >> rot) | (value << (32 - rot))) & 0xFFFFFFFF if rot else value

# PLT entries: add ip, pc, #a ; add ip, ip, #b ; ldr pc, [ip, #c]!
plt = {}
ps = sec['.plt']
for a in range(ps[3], ps[3] + ps[5] - 8, 4):
    w = struct.unpack_from('<III', data, offset(a))
    if w[0] >> 12 == 0xE28FC and w[1] >> 12 == 0xE28CC and w[2] >> 12 == 0xE5BCF:
        slot = (a + 8 + imm(w[0]) + imm(w[1]) + (w[2] & 0xFFF)) & 0xFFFFFFFF
        if slot in got:
            plt[a] = got[slot]
            plt[a - 4] = got[slot]

def text_at(addr):
    o = offset(addr)
    if o is None:
        return None
    raw = data[o:o + 160].split(b'\0')[0]
    if len(raw) >= 2:
        try:
            s = raw.decode('utf-8')
            if all(c.isprintable() or c in '\r\n\t' for c in s):
                return s
        except UnicodeDecodeError:
            pass
    wide = data[o:o + 160]
    s = ''
    for i in range(0, len(wide) - 1, 2):
        c = wide[i] | wide[i + 1] << 8
        if c == 0:
            break
        if not (32 <= c < 127 or 0x4E00 <= c < 0x9FFF):
            return None
        s += chr(c)
    return s if len(s) >= 2 else None

def describe(addr):
    if addr in copies:
        return 'sym ' + copies[addr]
    s = text_at(addr)
    return None if s is None else repr(s)

t = sec['.text']
regs = {}
for a in range(t[3], t[3] + t[5], 4):
    ins = struct.unpack_from('<I', data, offset(a))[0]
    out = None
    if ins & 0x0F000000 == 0x0B000000 or ins & 0xFF000000 == 0xEA000000:
        d = ins & 0xFFFFFF
        if d & 0x800000:
            d -= 0x1000000
        target = a + 8 + d * 4
        if target in plt:
            out = 'call ' + plt[target]
        elif ins & 0x0F000000 == 0x0B000000:
            out = 'call local_%x' % target
    elif ins & 0x0F7F0000 == 0x051F0000:  # ldr rd, [pc, #x]
        lit = a + 8 + (ins & 0xFFF) * (1 if ins & 0x800000 else -1)
        o = offset(lit)
        if o is not None:
            value = struct.unpack_from('<I', data, o)[0]
            d = describe(value) if value > 0x10000 else None
            if d:
                out = 'ref ' + d
    elif ins & 0x0FF00000 == 0x03000000:  # movw
        regs[ins >> 12 & 15] = (ins >> 4 & 0xF000) | (ins & 0xFFF)
    elif ins & 0x0FF00000 == 0x03400000:  # movt
        r = ins >> 12 & 15
        if r in regs:
            value = regs[r] | ((ins >> 4 & 0xF000) | (ins & 0xFFF)) << 16
            d = describe(value)
            if d:
                out = 'ref ' + d
    elif ins & 0xFFFF0000 == 0xE92D0000 and ins & 0x4000:
        out = '---- function %x' % a
    elif ins & 0xFFF00000 == 0xE3500000:  # cmp rn, #imm
        out = 'cmp r%d, #%d' % (ins >> 16 & 15, imm(ins))
    if out:
        sys.stdout.buffer.write(('%x %s\n' % (a, out)).encode('utf-8'))
