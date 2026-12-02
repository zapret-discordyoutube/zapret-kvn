"""Five BRUTAL concepts for the dashboard scene (design sketch). No characters: instruments, light and type.
Palette of the statistics site: near-black, bone white, one electric blue. Plain traffic is bone white before the tunnel, locked traffic is blue after it."""
import math, os, random, sys
from PIL import Image, ImageDraw, ImageFont, ImageFilter
from scenes import W, H, S, CX, CY, LEFT, RIGHT, FPS, LOOP, speed, mbps, phase, packets, Cv, sc, lerp, clamp, mix, flag_nl

MONO = "/usr/share/fonts/truetype/dejavu/DejaVuSansMono.ttf"; MONOB = "/usr/share/fonts/truetype/dejavu/DejaVuSansMono-Bold.ttf"; SANSB = "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"
def f(path, px): return ImageFont.truetype(path, int(px * S))
BONE = (236, 231, 221); BLUE = (91, 108, 255); ICE = (150, 170, 255); DIM = (96, 98, 108); BLACK = (7, 8, 10); GREEN = (46, 194, 126)

class B(Cv):
    def mono(self, x, y, s, px, fill=BONE, anchor="lm", bold=False): self.d.text((x * S, y * S), s, font=f(MONOB if bold else MONO, px), fill=fill, anchor=anchor)
    def big(self, x, y, s, px, fill=BONE, anchor="ls"): self.d.text((x * S, y * S), s, font=f(SANSB, px), fill=fill, anchor=anchor)
    def rect(self, x0, y0, x1, y1, fill=None, outline=None, w=1): self.d.rectangle(sc(x0, y0, x1, y1), fill=fill, outline=outline, width=int(w * S))

def base(t, grid=True):
    cv = B((8, 9, 12), (5, 6, 8))
    if grid:
        for x in range(0, W, 40): cv.line([(x, 0), (x, H)], (255, 255, 255, 9), 1)
        for y in range(0, H, 40): cv.line([(0, y), (W, y)], (255, 255, 255, 9), 1)
    return cv
def nodes(cv, v, t, line_y=150):
    cv.rect(LEFT - 26, line_y - 26, LEFT + 26, line_y + 26, None, BONE, 2); cv.rect(LEFT - 14, line_y - 14, LEFT + 14, line_y + 14, BONE)
    cv.mono(LEFT, line_y + 44, "ЭТОТ ПК", 11, BONE, "mm", True)
    x = RIGHT; cv.rect(x - 26, line_y - 26, x + 26, line_y + 26, None, BLUE, 2)
    for i, c in enumerate([(174, 28, 40), (255, 255, 255), (33, 70, 139)]): cv.rect(x - 18, line_y - 18 + i * 12, x + 18, line_y - 6 + i * 12, c)
    cv.mono(x, line_y + 44, "TINANANA · TIMAMA", 11, BONE, "mm", True)
def hud(cv, v, label):
    cv.mono(24, 24, label, 11, DIM, "lm", True); n = f"{mbps(v):.1f}"
    cv.big(24, H - 22, n, 54, BONE); wnum = cv.d.textlength(n, font=f(SANSB, 54)) / S
    cv.mono(34 + wnum, H - 42, "МБ/С ↓", 12, BONE, "lm", True); cv.mono(34 + wnum, H - 24, f"{mbps(v) * 0.12:.1f} ↑", 12, DIM, "lm", True)
    for i in range(20): a = i / 19; cv.rect(W - 24 - 160 + i * 8, 20, W - 24 - 160 + i * 8 + 5, 28, BLUE if a <= v else (40, 42, 54))
def button(cv, v, t, r=36):
    cv.ell(CX, CY, r + 8, r + 8, (7, 8, 10, 235), None)
    for k in range(60):
        a = math.radians(k * 6 - 90); l = 9 if k % 5 == 0 else 4; col = BLUE if k / 60 <= v else (60, 62, 74)
        cv.line([(CX + (r + 8) * math.cos(a), CY + (r + 8) * math.sin(a)), (CX + (r + 8 - l) * math.cos(a), CY + (r + 8 - l) * math.sin(a))], col, 1.4)
    cv.ell(CX, CY, r - 4, r - 4, (14, 15, 20), BONE, 2.5)
    cv.d.arc(sc(CX - 13, CY - 12, CX + 13, CY + 14), -50, 230, fill=BONE, width=int(3 * S)); cv.line([(CX, CY - 18), (CX, CY - 1)], BONE, 3)
def lockmark(cv, x, y, k=1.0, col=ICE):
    cv.rect(x - 4 * k, y, x + 4 * k, y + 6 * k, col); cv.d.arc(sc(x - 3 * k, y - 6 * k, x + 3 * k, y + 2 * k), 180, 360, fill=col, width=int(1.6 * k * S))

# ---------------------------------------------------------------- 1. STREAM: thousands of squares squeezed through a monolith
def scene_stream(t):
    v = speed(t); cv = base(t); nodes(cv, v, t); rnd = random.Random(7); n = 90 + int(520 * v * v); ph = phase("s1", t, 1.6)
    lanes = 9
    for i in range(n):
        lane = i % lanes; s = ((i * 0.6180339 + ph * (1 + 0.04 * lane)) % 1.0); x = lerp(LEFT + 40, RIGHT - 40, s)
        squeeze = 1.0 - clamp(1 - abs(x - CX) / 150) ** 1.6 * 0.92; y = CY + (lane - (lanes - 1) / 2) * 11 * squeeze + 2 * math.sin(i)
        post = x > CX; col = ICE if post else BONE; sz = 1.6 + 1.4 * ((i * 7) % 3 == 0)
        cv.rect(x - sz, y - sz * 0.8, x + sz * 1.6, y + sz * 0.8, col + (230 if post else 190,))
    for i in range(int(18 + 60 * v)):                                # upload, back and dim
        s = ((i * 0.37 + (1 - phase("s1", t, 0.9)) * 1.0) % 1.0); x = lerp(RIGHT - 40, LEFT + 40, s); cv.rect(x, CY + 62 + (i % 3) * 6, x + 3, CY + 63 + (i % 3) * 6, DIM)
    cv.glow(lambda d: d.rectangle(sc(CX - 6, 50, CX + 6, 250), fill=BLUE + (255,)), 10, 0.25 + 0.6 * v)
    cv.rect(CX - 22, 36, CX + 22, 264, (12, 13, 17), BONE, 2)
    for k in range(9): cv.line([(CX - 22, 52 + k * 24), (CX + 22, 52 + k * 24)], (255, 255, 255, 40), 1)
    button(cv, v, t, 30); hud(cv, v, "01 / ПОТОК"); return cv.out()

# ---------------------------------------------------------------- 2. SCOPE: an oscilloscope, jagged raw signal in, clean locked sine out
def scene_scope(t):
    v = speed(t); cv = base(t, False); cv.rect(60, 40, W - 60, H - 88, (6, 14, 12), (60, 90, 80), 1.5)
    for i in range(1, 10): cv.line([(60 + i * (W - 120) / 10, 40), (60 + i * (W - 120) / 10, H - 88)], (60, 120, 100, 50), 1)
    for j in range(1, 6): cv.line([(60, 40 + j * (H - 128) / 6), (W - 60, 40 + j * (H - 128) / 6)], (60, 120, 100, 50), 1)
    for i in range(0, 101): x = 60 + i * (W - 120) / 100; cv.line([(x, CY - 3), (x, CY + 3)], (90, 160, 140, 130), 1)
    def trace(tt, vv):
        pts = []; rnd = random.Random(int(tt * 300));
        for k in range(0, 551):
            x = 70 + k * (W - 140) / 550; u = k / 550; amp = 10 + 62 * vv
            if u < 0.5: y = CY + amp * (0.55 * math.sin(u * 44 + tt * 28 * (0.3 + vv)) + 0.45 * (rnd.random() * 2 - 1) * (0.4 + vv))   # raw: noisy
            else: y = CY + amp * math.sin(u * 30 + tt * 40 * (0.3 + vv))                                                               # locked: clean
            pts.append((x, y))
        return pts
    for age in range(6, -1, -1):                                       # phosphor persistence
        tt = ((t - age / LOOP * 0.7) % 1.0); pts = trace(tt, speed(tt)); a = int(255 * (0.18 + 0.82 * (1 - age / 7)) ** 2)
        left = [p for p in pts if p[0] < CX]; right = [p for p in pts if p[0] >= CX]
        cv.glow(lambda d, l=left, r=right, a=a: (d.line([(x * S, y * S) for x, y in l], fill=BONE + (a,), width=3 * S), d.line([(x * S, y * S) for x, y in r], fill=ICE + (a,), width=3 * S)), 2, 0.5)
        cv.line(left, BONE + (a,), 1.6); cv.line(right, ICE + (a,), 1.6)
    cv.rect(CX - 3, 40, CX + 3, H - 88, BLUE); button(cv, v, t, 30)
    cv.mono(72, 62, "CH1  СЫРОЙ ТРАФИК", 11, BONE, "lm", True); cv.mono(W - 72, 62, "ЗАШИФРОВАНО  CH2", 11, ICE, "rm", True)
    cv.rect(72, H - 118, 90, H - 100, BONE); cv.mono(98, H - 109, "ЭТОТ ПК", 11, BONE, "lm", True); cv.rect(W - 90, H - 118, W - 72, H - 100, None, BLUE, 2); cv.mono(W - 98, H - 109, "TINANANA · TIMAMA", 11, BONE, "rm", True); hud(cv, v, "02 / ОСЦИЛЛОГРАФ"); return cv.out()

# ---------------------------------------------------------------- 3. FIBRE: light pulses in a bundle of fibres, long-exposure streaks
def scene_fibre(t):
    v = speed(t); cv = base(t, False); nodes(cv, v, t)
    fibres = 9
    def fy(k, x):
        spread = (k - (fibres - 1) / 2) * 7; u = (x - LEFT) / (RIGHT - LEFT); open_ = (1 - clamp(abs(x - CX) / 90)) ** 2     # the bundle pinches in the clamp
        return CY + spread * 2.6 * (1 - 0.88 * open_) + 18 * math.sin(u * 5 + k) * (1 - open_) * 0.7
    for k in range(fibres): cv.line([(x, fy(k, x)) for x in range(LEFT + 30, RIGHT - 30, 10)], (255, 255, 255, 70), 1.2)
    ph = phase("f3", t, 1.4)
    for k in range(fibres):
        for j in range(2 + int(5 * v)):
            s = ((j / (2 + int(5 * v)) + ph * (0.8 + 0.07 * k) + k * 0.113) % 1.0); x0 = lerp(LEFT + 30, RIGHT - 30, s); ln = 30 + 190 * v
            xs = [x0 - ln * q / 10 for q in range(11)]; xs = [x for x in xs if LEFT + 30 < x < RIGHT - 30]
            if len(xs) < 2: continue
            for q in range(len(xs) - 1):
                a = int(255 * (1 - q / len(xs)) ** 1.5); col = ICE if xs[q] > CX else BONE
                cv.line([(xs[q], fy(k, xs[q])), (xs[q + 1], fy(k, xs[q + 1]))], col + (a,), 3.2 if q < 3 else 2)
            hx = xs[0]; cv.glow(lambda d, hx=hx, k=k, c=(ICE if hx > CX else BONE): d.ellipse(sc(hx - 3, fy(k, hx) - 3, hx + 3, fy(k, hx) + 3), fill=c + (255,)), 4, 0.9)
    cv.glow(lambda d: d.rectangle(sc(CX - 150, CY - 1.5, CX + 150, CY + 1.5), fill=ICE + (255,)), 6, 0.15 + 0.85 * v)           # anamorphic flare
    cv.rect(CX - 16, 70, CX + 16, 230, (10, 11, 15), BONE, 2); button(cv, v, t, 30); hud(cv, v, "03 / ВОЛОКНО"); return cv.out()

# ---------------------------------------------------------------- 4. BYTES: plain text scrolls in, hex ciphertext scrolls out
WORDS = ["GET /index.html HTTP/1.1", "Host: example.com", "User-Agent: Mozilla", "Accept: text/html", "Cookie: sid=9f31", "POST /api/login", "Content-Length: 412", "Referer: https://", "Connection: keep-alive", "Accept-Language: ru", "DNS A example.org", "SNI = youtube.com"]
def scene_bytes(t):
    v = speed(t); cv = base(t, False); nodes(cv, v, t, 66)
    rows = 6; ph = phase("b4", t, 3.0)
    for r in range(rows):
        y = 134 + r * 19; off = (ph * (900 + 220 * r) + r * 130) % 900; cv.mono(LEFT + 20, y, f"{r + 1:02d}", 9, DIM, "lm")
        for seg in range(-1, 4):
            w = WORDS[(r * 3 + seg) % len(WORDS)]; x = LEFT + 50 + seg * 300 + off % 300 - 0
            if x > CX - 24: continue
            for ci, ch in enumerate(w):
                cx_ = x + ci * 6.6
                if cx_ < LEFT + 40 or cx_ > CX - 24: continue
                a = clamp((CX - 24 - cx_) / 160); cv.mono(cx_, y, ch, 11, BONE if ci % 11 else ICE, "lm");
        rnd = random.Random(r * 77 + int(ph * 40 * (1 + r))); x = CX + 36
        while x < RIGHT - 30:
            hx = f"{rnd.randrange(256):02X}"; a = 255 if rnd.random() < 0.35 + 0.5 * v else 120; cv.mono(x, y, hx, 11, ICE + (a,), "lm", rnd.random() < 0.2); x += 20
    cv.glow(lambda d: d.rectangle(sc(CX - 3, 124, CX + 3, 262), fill=BLUE + (255,)), 8, 0.4 + 0.5 * v); cv.rect(CX - 2, 124, CX + 2, 262, BLUE)
    cv.mono(CX - 44, 120, "ОТКРЫТО", 10, BONE, "rm", True); cv.mono(CX + 44, 120, "ШИФР", 10, ICE, "lm", True)
    button(cv, v, t, 28); hud(cv, v, "04 / БАЙТЫ"); return cv.out()

# ---------------------------------------------------------------- 5. GAUGE: a big dial, a needle at the live speed, chevrons along a ruled line
def scene_gauge(t):
    v = speed(t); cv = base(t, False); nodes(cv, v, t, 120)
    cv.line([(LEFT + 40, 120), (RIGHT - 40, 120)], (255, 255, 255, 60), 1)
    for k in range(0, 181):
        x = lerp(LEFT + 40, RIGHT - 40, k / 180); l = 8 if k % 10 == 0 else 3; cv.line([(x, 120 + 16), (x, 120 + 16 + l)], (255, 255, 255, 70 if k % 10 else 140), 1)
    ph = phase("g5", t, 1.7)
    for i in range(3 + int(10 * v)):
        s = (i / (3 + int(10 * v)) + ph) % 1.0; x = lerp(LEFT + 40, RIGHT - 40, s); col = ICE if x > CX else BONE; sz = 9
        cv.poly([(x - sz, 120 - sz), (x + 2, 120), (x - sz, 120 + sz), (x - sz + 5, 120)], col)
    cx_, cy_, R = CX, 260, 118                                                  # the dial under the button
    for k in range(0, 61):
        a = math.radians(180 + k * 3); ln = 14 if k % 10 == 0 else 6; col = BLUE if k / 60 <= v else (60, 62, 74)
        cv.line([(cx_ + R * math.cos(a), cy_ + R * math.sin(a)), (cx_ + (R - ln) * math.cos(a), cy_ + (R - ln) * math.sin(a))], col, 2 if k % 10 == 0 else 1.2)
        if k % 10 == 0: cv.mono(cx_ + (R + 14) * math.cos(a), cy_ + (R + 14) * math.sin(a), f"{int(k / 60 * 24)}", 9, DIM, "mm")
    a = math.radians(180 + v * 180); cv.glow(lambda d: d.line([(cx_ * S, cy_ * S), ((cx_ + (R - 8) * math.cos(a)) * S, (cy_ + (R - 8) * math.sin(a)) * S)], fill=BLUE + (255,), width=4 * S), 5, 0.9)
    cv.line([(cx_, cy_), (cx_ + (R - 8) * math.cos(a), cy_ + (R - 8) * math.sin(a))], BONE, 2.4); cv.ell(cx_, cy_, 7, 7, BONE)
    button(cv, v, t, 28); hud(cv, v, "05 / ЦИФЕРБЛАТ"); return cv.out()

SCENES = {"1-potok": scene_stream, "2-oscillograf": scene_scope, "3-volokno": scene_fibre, "4-bajty": scene_bytes, "5-ciferblat": scene_gauge}

def contact_sheet(fn):
    frames = [fn(k) for k in (0.02, 0.22, 0.5, 0.78)]; labels = ["тихо", "разгоняется", "быстро", "успокаивается"]
    sheet = Image.new("RGB", (W, H * 4 + 3 * 8), (0, 0, 0)); d = ImageDraw.Draw(sheet)
    for i, im in enumerate(frames): sheet.paste(im, (0, i * (H + 8))); d.text((W - 16, i * (H + 8) + H - 14), labels[i], font=ImageFont.truetype(MONO, 12), fill=(255, 255, 255), anchor="rm")
    return sheet

if __name__ == "__main__":
    import imageio.v2 as iio, numpy as np
    os.makedirs("out2", exist_ok=True); which = [a for a in sys.argv[1:] if not a.startswith("--")] or list(SCENES)
    for name in which:
        fn = SCENES[name]; contact_sheet(fn).save(f"out2/{name}.png")
        if "--sheets" not in sys.argv:
            frames = [fn(k / LOOP) for k in range(LOOP)]
            iio.mimsave(f"out2/{name}.mp4", [np.asarray(x) for x in frames], fps=FPS, macro_block_size=2, quality=8)
            frames[0].save(f"out2/{name}.gif", save_all=True, append_images=[x.convert("P", palette=Image.ADAPTIVE) for x in frames[1:]], duration=int(1000 / FPS), loop=0)
        print("done", name, flush=True)
