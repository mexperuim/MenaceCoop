# Compares the [LOADLAB] lines of host (m1.log) and guest (m2.log) of one Run-Slot -Mode loadout run.
import re, sys
def read(p):
    d, say = {}, []
    for l in open(p, encoding='utf-8', errors='replace'):
        m = re.search(r'\[LOADLAB\] \[DEVTOOLS\] (.*)', l)
        if not m: continue
        t = m.group(1).strip(); k = re.match(r'(stock|units|state) (\S+): (.*)', t)
        if k: d[k.group(2), k.group(1)] = k.group(3)
        else: say.append(t)
    return d, say
def stock(s): return {a: int(b) for a, b in re.findall(r'(\S+)=(\d+)/', s or '')}
h, hs = read(sys.argv[1] + '/m1.log'); g, gs = read(sys.argv[1] + '/m2.log')
print('HOST SAID'); print(*('  ' + x[:170] for x in hs), sep='\n'); print('GUEST SAID'); print(*('  ' + x[:170] for x in gs), sep='\n')
prev = None
for step in dict.fromkeys(k[0] for k in h):
    a, b = stock(h.get((step, 'stock'))), stock(g.get((step, 'stock')))
    out = [f'host {sum(a.values())} guest {sum(b.values())}']
    if prev is not None:
        ch = {k: a.get(k, 0) - prev.get(k, 0) for k in {*a, *prev} if a.get(k, 0) != prev.get(k, 0)}
        out.append(f'host change {ch}' if ch else 'host unchanged')
    df = {k: (a.get(k, 0), b.get(k, 0)) for k in {*a, *b} if a.get(k, 0) != b.get(k, 0)}
    if df: out.append(f'STOCK DIFFERS ({len(df)} kinds, host/guest): {dict(list(df.items())[:6])}')
    for w in ('units', 'state'):
        x, y = h.get((step, w)), g.get((step, w))
        if x != y:
            sep = ' ' if w == 'units' else ' | '
            out.append(f'{w.upper()} DIFFER: ' + ' || '.join(f'{p[:260]} <> {q[:260]}' for p, q in zip((x or '-').split(sep), (y or '-').split(sep)) if p != q))
    print(f'[{step}] ' + '; '.join(out)); prev = a
