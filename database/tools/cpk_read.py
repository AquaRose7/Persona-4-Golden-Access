"""Minimal read-only CRI CPK reader: list files, extract one (CRILAYLA aware)."""
import struct, sys

def decrypt_utf(b):
    out = bytearray(len(b)); m, t = 0x655F, 0x4115
    for i, x in enumerate(b):
        out[i] = x ^ (m & 0xFF); m = (m * t) & 0xFFFFFFFF
    return bytes(out)

def read_utf(buf):
    if buf[:4] != b'@UTF':
        buf = decrypt_utf(buf)
        assert buf[:4] == b'@UTF', 'no @UTF'
    size = struct.unpack('>I', buf[4:8])[0]
    d = buf[8:8 + size]
    rows_off, str_off, data_off, name_off = struct.unpack('>IIII', d[0:16])
    rows_off &= 0xFFFF   # u16 version, then u16 rows offset (ACB tables have version 1)
    ncol, rowlen, nrow = struct.unpack('>HHI', d[16:24])
    def cstr(o):
        if str_off + o >= len(d): return ''
        e = d.find(b'\0', str_off + o); e = len(d) if e < 0 else e
        return d[str_off + o:e].decode('utf-8', 'replace')
    fmts = {0: '>B', 1: '>b', 2: '>H', 3: '>h', 4: '>I', 5: '>i', 6: '>Q', 7: '>q', 8: '>f'}
    def val(t, p):
        if t in fmts:
            f = fmts[t]; n = struct.calcsize(f); return struct.unpack(f, d[p:p + n])[0], n
        if t == 0xA:
            return cstr(struct.unpack('>I', d[p:p + 4])[0]), 4
        if t == 0xB:
            o, n = struct.unpack('>II', d[p:p + 8]); return d[data_off + o:data_off + o + n], 8
        raise ValueError(t)
    cols = []; p = 24
    for _ in range(ncol):
        flag = d[p]; nm = cstr(struct.unpack('>I', d[p + 1:p + 5])[0]); p += 5
        st, ty = flag & 0xF0, flag & 0x0F; const = None
        if st in (0x30, 0x70):
            const, n = val(ty, p); p += n
        cols.append((nm, st, ty, const))
    rows = []
    for r in range(nrow):
        q = rows_off + r * rowlen; row = {}
        for nm, st, ty, const in cols:
            if st == 0x50:
                row[nm], n = val(ty, q); q += n
            elif st in (0x30, 0x70): row[nm] = const
            else: row[nm] = None
        rows.append(row)
    return rows

def crilayla(src, out_size):
    assert src[:8] == b'CRILAYLA'
    usize, hoff = struct.unpack('<II', src[8:16])
    prefix = src[16 + hoff:16 + hoff + 0x100]
    out = bytearray(usize + 0x100)
    comp = src[16:16 + hoff]
    pos = [len(comp) - 1, 0]  # byte index, bits left
    def bits(n):
        v = 0
        for _ in range(n):
            if pos[1] == 0:
                cur = comp[pos[0]]; pos[0] -= 1; pos[1] = 8; bits.cur = cur
            pos[1] -= 1
            v = (v << 1) | ((bits.cur >> pos[1]) & 1)
        return v
    bits.cur = 0
    w = usize - 1
    lens = [2, 3, 5, 8]
    while w >= 0:
        if bits(1):
            off = w + 3 + bits(13); ln = 3
            lvl = 0
            while True:
                b = bits(lens[lvl]); ln += b
                if b != (1 << lens[lvl]) - 1: break
                if lvl < 3: lvl += 1
            for _ in range(ln):
                out[w + 0x100] = out[off + 0x100]; w -= 1; off -= 1
                if w < 0: break
        else:
            out[w + 0x100] = bits(8); w -= 1
    out[:0x100] = prefix
    return bytes(out)

class Cpk:
    def __init__(self, path):
        self.f = open(path, 'rb')
        h = self.f.read(0x800)
        assert h[:4] == b'CPK '
        hdr = read_utf(h[0x10:])[0]
        self.hdr = hdr
        toc = hdr['TocOffset']; content = hdr['ContentOffset']
        self.base = min(toc, content) if toc else content
        self.f.seek(toc); th = self.f.read(0x10); tsize = struct.unpack('<Q', th[8:16])[0]
        self.files = read_utf(self.f.read(tsize))
    def path(self, r):
        return ((r['DirName'] or '') + '/' + r['FileName']).lstrip('/')
    def read(self, r):
        self.f.seek(self.base + r['FileOffset']); b = self.f.read(r['FileSize'])
        if r['ExtractSize'] and r['ExtractSize'] != r['FileSize'] and b[:8] == b'CRILAYLA':
            return crilayla(b, r['ExtractSize'])
        return b

if __name__ == '__main__':
    c = Cpk(sys.argv[1])
    for r in c.files[:int(sys.argv[2]) if len(sys.argv) > 2 else 40]:
        print(c.path(r), r['FileSize'], r['ExtractSize'])
    print(len(c.files), 'files')
