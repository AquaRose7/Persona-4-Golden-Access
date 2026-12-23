"""Do any of P4G's sounds use CRI 3D positioning? (2026-12-21, see database/P4G_VS_P3R.md "The game's sounds".)

Usage: python database/tools/acb_pan_survey.py database/tools "<P4G folder>/data.cpk"

Reads every ACB in the archive and histograms the command opcodes of its sequences, synths and tracks (each Command blob
is a run of u16 opcode, u8 length, data). A setting that is the same in every cue shows one value; 3D positioning would
show as values that differ between cues (and per-cue distance settings).
"""
import sys, os, struct, collections
sys.path.insert(0, sys.argv[1])
from cpk_read import Cpk, read_utf

c = Cpk(sys.argv[2])
for r in [r for r in c.files if c.path(r).lower().endswith('.acb')]:
    acb = read_utf(c.read(r))[0]
    ops = collections.Counter(); vals = collections.defaultdict(collections.Counter)
    for t in ('SynthCommandTable', 'TrackEventTable', 'SeqCommandTable', 'TrackCommandTable', 'CommandTable'):
        raw = acb.get(t)
        if not (isinstance(raw, (bytes, bytearray)) and len(raw) > 8): continue
        for row in read_utf(bytes(raw)):
            b = row.get('Command') or b''
            p = 0
            while p + 3 <= len(b):
                op = struct.unpack('>H', b[p:p + 2])[0]; n = b[p + 2]; data = b[p + 3:p + 3 + n]; p += 3 + n
                ops[(t[:5], op, n)] += 1; vals[(t[:5], op, n)][data.hex()] += 1
    print('==', c.path(r))
    for k, v in sorted(ops.items()):
        print(f'  {k[0]} op 0x{k[1]:04x} len {k[2]}: {v}x, {len(vals[k])} distinct, e.g. {vals[k].most_common(3)}')
