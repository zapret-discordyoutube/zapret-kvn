"""Five new designs for the LINE between this PC and the server (the arrows are replaced). The dial, the button and the numbers stay as the owner chose them.
Palette: near-black, bone white before the tunnel, electric blue after it."""
import math, os, random, sys
from PIL import Image, ImageDraw, ImageFont
from scenes import W, H, S, CX, CY, LEFT, RIGHT, FPS, LOOP, speed, mbps, phase, Cv, sc, lerp, clamp, mix
from scenes2 import B, base, nodes, hud, button, lockmark, MONO, MONOB, BONE, BLUE, ICE, DIM, f

LY = 120; X0 = LEFT + 40; X1 = RIGHT - 40
def thread(cv, v, glow=True):
    cv.line([(X0, LY), (CX, LY)], (255, 255, 255, 60), 1); cv.line([(CX, LY), (X1, LY)], BLUE + (110,), 1)
    if glow: cv.glow(lambda d: d.line([(CX * S, LY * S), (X1 * S, LY * S)], fill=BLUE + (255,), width=2 * S), 6, 0.25 + 0.5 * v)

def dial(cv, v):
    cx_, cy_, R = CX, 260, 118
    for k in range(0, 61):
        a = math.radians(180 + k * 3); ln = 14 if k % 10 == 0 else 6; col = BLUE if k / 60 <= v else (60, 62, 74)
        cv.line([(cx_ + R * math.cos(a), cy_ + R * math.sin(a)), (cx_ + (R - ln) * math.cos(a), cy_ + (R - ln) * math.sin(a))], col, 2 if k % 10 == 0 else 1.2)
        if k % 10 == 0: cv.mono(cx_ + (R + 14) * math.cos(a), cy_ + (R + 14) * math.sin(a), f"{int(k / 60 * 24)}", 9, DIM, "mm")
    a = math.radians(180 + v * 180); cv.glow(lambda d: d.line([(cx_ * S, cy_ * S), ((cx_ + (R - 8) * math.cos(a)) * S, (cy_ + (R - 8) * math.sin(a)) * S)], fill=BLUE + (255,), width=4 * S), 5, 0.9)
    cv.line([(cx_, cy_), (cx_ + (R - 8) * math.cos(a), cy_ + (R - 8) * math.sin(a))], BONE, 2.4); cv.ell(cx_, cy_, 7, 7, BONE)

# ---- 1. WAVE: a standing-and-travelling wave; raw and ragged before the tunnel, one clean blue sine after it
def fx_wave(cv, v, t):
    thread(cv, v, False); ph = phase("w1", t, 1.0) * 2 * math.pi * 3.0; amp = 3 + 30 * v
    for layer, (k, w, al) in enumerate([(0.055, 1.0, 255), (0.037, -0.7, 120), (0.083, 1.6, 70)]):
        lt = []; rt = []
        for i in range(0, 421):
            x = lerp(X0, X1, i / 420); u = i / 420; env = math.sin(math.pi * u) ** 0.6
            rag = 0.0
            if x < CX: rag = 0.45 * math.sin(x * 0.31 + ph * 2.3) * math.sin(x * 0.11 - ph) + 0.25 * math.sin(x * 0.7 + ph * 3.1)
            y = LY + amp * env * (math.sin(x * k * 1.6 - ph * w + layer) * (0.55 if layer else 1.0) + (rag if layer == 0 else 0))
            (lt if x <= CX else rt).append((x, y))
        cv.glow(lambda d, l=lt, r=rt, al=al: (d.line([(a * S, b * S) for a, b in r], fill=BLUE + (al,), width=3 * S)), 4, 0.8 if layer == 0 else 0.3)
        cv.line(lt, BONE + (al,), 2.0 if layer == 0 else 1.0); cv.line(rt, ICE + (al,), 2.0 if layer == 0 else 1.0)
    cv.mono(X0, LY + 54, "СЫРОЙ ТРАФИК", 9, DIM, "lm", True); cv.mono(X1, LY + 54, "ЗАШИФРОВАНО", 9, ICE, "rm", True)

# ---- 2. COMETS: tapered light streaks with long fading tails on a glowing thread; faster and longer with traffic
BG = (8, 9, 12)
def fx_comets(cv, v, t):
    thread(cv, v); ph = phase("c2", t, 1.4); n = 4 + int(9 * v); tail = 70 + 190 * v
    for i in range(n):
        s = (i / n + ph) % 1.0; x = lerp(X0, X1, s); post = x > CX; col = ICE if post else BONE; bands = 36
        for j in range(bands):
            k = j / bands; xa = x - tail * k; xb = x - tail * (k + 1 / bands)
            if xb < X0: break
            hw = 5.5 * (1 - k) ** 1.1 + 0.4; c = mix(BG, col, (1 - k) ** 1.6)
            cv.poly([(xa, LY - hw), (xa, LY + hw), (xb, LY + hw * (1 - 1 / bands)), (xb, LY - hw * (1 - 1 / bands))], c)
        cv.glow(lambda d, x=x, col=col: d.ellipse(sc(x - 7, LY - 7, x + 7, LY + 7), fill=col + (255,)), 9, 0.95); cv.ell(x, LY, 4.2, 4.2, (255, 255, 255))
    for i in range(int(3 + 8 * v)):                                       # upload: thin dim sparks going back underneath
        s = (i * 0.173 + (1 - phase("c2u", t, 0.8))) % 1.0; x = lerp(X1, X0, s); cv.line([(x, LY + 16), (x + 22, LY + 16)], (96, 98, 108), 1.6)

# ---- 3. DUST: thousands of grains; a storm before the tunnel, parallel disciplined lanes after it
def fx_dust(cv, v, t):
    thread(cv, v, False); ph = phase("d3", t, 1.5); rnd = random.Random(11); n = 120 + int(620 * v); lanes = 7
    for i in range(n):
        lane = i % lanes; sp = 1 + 0.35 * ((i * 37) % 7) / 7; s = (i * 0.6180339 + ph * sp) % 1.0; x = lerp(X0, X1, s)
        wob = (rnd.random() * 2 - 1); storm = 26 * (0.4 + 0.6 * v) * wob + 6 * math.sin(i + t * 20); lane_y = (lane - (lanes - 1) / 2) * 6.5
        k = clamp((x - (CX - 90)) / 180)                                    # 0 = chaos, 1 = order, blended around the button
        y = LY + lerp(storm, lane_y, k); post = x > CX; col = ICE if post else BONE; sz = 1.3 + 1.2 * (i % 5 == 0)
        a = 200 if post else int(120 + 90 * (i % 3 == 0)); cv.rect(x - sz, y - sz * 0.7, x + sz * 1.7, y + sz * 0.7, col + (a,))
    cv.glow(lambda d: d.rectangle(sc(CX - 3, LY - 34, CX + 3, LY + 34), fill=BLUE + (255,)), 8, 0.2 + 0.6 * v)
    cv.mono(X0, LY + 54, "БЕСПОРЯДОК", 9, DIM, "lm", True); cv.mono(X1, LY + 54, "ПОРЯДОК", 9, ICE, "rm", True)

# ---- 4. CIPHER: readable words before the tunnel turn into locked blue blocks after it
WORDS = ["GET /", "Host:", "SNI", "200 OK", "Cookie", "POST", "ru-RU", "HTTP/2", "A1 7E", "TLS", "DNS A", "login"]
def fx_cipher(cv, v, t):
    thread(cv, v, False); ph = phase("k4", t, 1.0); n = 5 + int(8 * v); rnd = random.Random(5)
    for i in range(n):
        s = (i / n + ph) % 1.0; x = lerp(X0, X1, s); wi = (i * 5 + int(ph * n)) % len(WORDS) if False else i % len(WORDS)
        if x < CX - 30:
            a = int(255 * clamp((CX - 30 - x) / 120 + 0.35)); cv.mono(x, LY - 22 + (i % 2) * 44, WORDS[wi], 11, BONE + (a,), "mm", True); cv.line([(x, LY - 8 + (i % 2) * 16), (x, LY)], BONE + (80,), 1)
        else:
            rr = random.Random(i * 13 + int(t * 6)); hexs = "".join(rr.choice("0123456789ABCDEF") for _ in range(2)); w = 34
            cv.rect(x - w / 2, LY - 11, x + w / 2, LY + 11, (18, 22, 52), BLUE, 1.4); cv.mono(x, LY, hexs, 10, ICE, "mm", True)
            if i % 3 == 0: lockmark(cv, x, LY - 26, 1.0)
    cv.glow(lambda d: d.rectangle(sc(CX - 3, LY - 30, CX + 3, LY + 30), fill=BLUE + (255,)), 8, 0.3 + 0.5 * v)
    cv.mono(X0, LY + 54, "ЧИТАЕТСЯ", 9, DIM, "lm", True); cv.mono(X1, LY + 54, "ЗАПЕРТО", 9, ICE, "rm", True)

# ---- 5. SONAR: rings leave the button toward the server; how often follows the traffic; echoes return, dim
def fx_sonar(cv, v, t):
    thread(cv, v); ph = phase("s5", t, 1.2); n = 3 + int(7 * v); reach = X1 - CX
    for i in range(n):                                                        # raw side: bone ticks leaning into the button
        s = (i / n + ph) % 1.0; x = X0 + (CX - X0) * s; h = 6 + 18 * s * (0.3 + v)
        cv.rect(x - 1.2, LY - h, x + 1.2, LY + h, mix(BG, BONE, 0.25 + 0.75 * s))
    for i in range(n):
        s = (i / n + ph) % 1.0; x = CX + 30 + (reach - 30) * s; f_ = (1 - s) ** 1.1; R = 12 + 26 * s ** 0.6 + 14 * v; c = mix(BG, ICE, f_)
        cv.glow(lambda d, x=x, R=R, f_=f_: d.arc(sc(x - R, LY - R, x + R, LY + R), -62, 62, fill=BLUE + (255,), width=int(5 * S)), 6, 0.9 * f_)
        for w, cc in ((4.2, mix(BG, BLUE, f_)), (2.2, c)): cv.d.arc(sc(x - R, LY - R, x + R, LY + R), -62, 62, fill=cc, width=int(w * S))
    for i in range(int(2 + 5 * v)):                                           # echoes of the answer, going back, dim
        s = 1 - ((i * 0.21 + phase("s5e", t, 0.7)) % 1.0); x = CX + 30 + (reach - 30) * s; R = 9; cv.d.arc(sc(x - R, LY - R, x + R, LY + R), 118, 242, fill=mix(BG, DIM, 0.9), width=int(2 * S))

EFFECTS = {"1-volna": (fx_wave, "01 / ВОЛНА"), "2-komety": (fx_comets, "02 / КОМЕТЫ"), "3-pyl": (fx_dust, "03 / ПЫЛЬ"), "4-shifr": (fx_cipher, "04 / ШИФР"), "5-sonar": (fx_sonar, "05 / СОНАР")}
def make(name):
    fx, label = EFFECTS[name]
    def scene(t):
        v = speed(t); cv = base(t, False); nodes(cv, v, t, LY); fx(cv, v, t); dial(cv, v); button(cv, v, t, 28); hud(cv, v, label); return cv.out()
    return scene
def contact_sheet(fn):
    frames = [fn(k) for k in (0.02, 0.22, 0.5, 0.78)]; labels = ["тихо", "разгоняется", "быстро", "успокаивается"]
    sheet = Image.new("RGB", (W, H * 4 + 3 * 8), (0, 0, 0)); d = ImageDraw.Draw(sheet)
    for i, im in enumerate(frames): sheet.paste(im, (0, i * (H + 8))); d.text((W - 16, i * (H + 8) + H - 14), labels[i], font=ImageFont.truetype(MONO, 12), fill=(255, 255, 255), anchor="rm")
    return sheet
if __name__ == "__main__":
    import imageio.v2 as iio, numpy as np
    os.makedirs("out3", exist_ok=True); which = [a for a in sys.argv[1:] if not a.startswith("--")] or list(EFFECTS)
    for name in which:
        fn = make(name); contact_sheet(fn).save(f"out3/{name}.png")
        if "--sheets" not in sys.argv:
            frames = [fn(k / LOOP) for k in range(LOOP)]; iio.mimsave(f"out3/{name}.mp4", [np.asarray(x) for x in frames], fps=FPS, macro_block_size=2, quality=8)
        print("done", name, flush=True)
