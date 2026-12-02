"""Five concepts for the dashboard scene of Zapret KVN (a design sketch, not app code).
Every scene: the PC on the left, the server (flag + name) on the right, a centre button where the tunnel is,
packets that go in plain and come out LOCKED, and motion that follows the live speed (here: a made-up speed that swings slow -> fast -> slow).
Run: python scenes.py  -> out/<scene>.png (contact sheet), out/<scene>.gif, out/<scene>.mp4"""
import math, os, sys
from PIL import Image, ImageDraw, ImageFont, ImageFilter

W, H, S = 1100, 300, 2
FONT = "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf"; FONTB = "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"
def font(px, bold=False): return ImageFont.truetype(FONTB if bold else FONT, int(px * S))
CX, CY = 550, 150                  # the button / tunnel in the middle
LEFT, RIGHT = 95, 1005             # the PC and the server
FPS, LOOP = 30, 96

def speed(t):                      # 0..1 live speed over one loop: calm -> busy -> calm
    return 0.12 + 0.88 * (0.5 - 0.5 * math.cos(2 * math.pi * t)) ** 1.3
def mbps(v): return 0.6 + 23.0 * v * v

def sc(*xs): return [x * S for x in xs]
def lerp(a, b, k): return a + (b - a) * k
def clamp(x, a=0.0, b=1.0): return max(a, min(b, x))
def mix(c1, c2, k): return tuple(int(lerp(a, b, k)) for a, b in zip(c1, c2))

class Cv:
    def __init__(self, top, bottom):
        self.im = Image.new("RGBA", (W * S, H * S)); d = ImageDraw.Draw(self.im)
        for y in range(H * S): d.line([(0, y), (W * S, y)], fill=mix(top, bottom, y / (H * S)) + (255,))
        self.d = ImageDraw.Draw(self.im)
    def glow(self, draw_fn, radius=10, alpha=1.0):
        layer = Image.new("RGBA", self.im.size, (0, 0, 0, 0)); draw_fn(ImageDraw.Draw(layer))
        blur = layer.filter(ImageFilter.GaussianBlur(radius * S))
        if alpha < 1: blur.putalpha(blur.getchannel("A").point(lambda a: int(a * alpha)))
        self.im.alpha_composite(blur); self.d = ImageDraw.Draw(self.im)
    def overlay(self, draw_fn):
        layer = Image.new("RGBA", self.im.size, (0, 0, 0, 0)); draw_fn(ImageDraw.Draw(layer)); self.im.alpha_composite(layer); self.d = ImageDraw.Draw(self.im)
    def ell(self, x, y, rx, ry, fill, outline=None, w=1): self.d.ellipse(sc(x - rx, y - ry, x + rx, y + ry), fill=fill, outline=outline, width=int(w * S))
    def rr(self, x0, y0, x1, y1, r, fill, outline=None, w=1): self.d.rounded_rectangle(sc(x0, y0, x1, y1), radius=r * S, fill=fill, outline=outline, width=int(w * S))
    def poly(self, pts, fill): self.d.polygon([(x * S, y * S) for x, y in pts], fill=fill)
    def line(self, pts, fill, w=1): self.d.line([(x * S, y * S) for x, y in pts], fill=fill, width=int(w * S), joint="curve")
    def text(self, x, y, s, px, fill, bold=False, anchor="mm"): self.d.text((x * S, y * S), s, font=font(px, bold), fill=fill, anchor=anchor)
    def out(self): return self.im.resize((W, H), Image.LANCZOS).convert("RGB")

# ---------------------------------------------------------------- shared pieces
GREEN = (46, 194, 126); WHITE = (240, 240, 240); GOLD = (255, 200, 70); INK = (30, 30, 34)
def flag_nl(cv, x, y, r, t=0):
    cv.ell(x, y, r + 5, r + 5, None, outline=GREEN + (200,), w=2)
    cv.glow(lambda d: d.ellipse(sc(x - r - 6, y - r - 6, x + r + 6, y + r + 6), outline=GREEN + (180,), width=3 * S), 5, 0.8)
    m = Image.new("L", (W * S, H * S), 0); ImageDraw.Draw(m).ellipse(sc(x - r, y - r, x + r, y + r), fill=255)
    fl = Image.new("RGBA", cv.im.size, (0, 0, 0, 0)); fd = ImageDraw.Draw(fl)
    for i, c in enumerate([(174, 28, 40), (255, 255, 255), (33, 70, 139)]):
        fd.rectangle(sc(x - r, y - r + i * 2 * r / 3, x + r, y - r + (i + 1) * 2 * r / 3 + 1), fill=c + (255,))
    cv.im.paste(fl, (0, 0), m); cv.d = ImageDraw.Draw(cv.im)
    cv.rr(x - 62, y + r + 12, x + 62, y + r + 32, 8, (20, 22, 28, 170)); cv.text(x, y + r + 22, "Tinanana · Timama", 12, WHITE)
def pc(cv, x, y, t=0):
    cv.rr(x - 26, y - 20, x + 26, y + 12, 5, (40, 44, 50), outline=GREEN + (255,), w=2); cv.rr(x - 21, y - 15, x + 21, y + 7, 3, (24, 28, 34))
    cv.line([(x, y + 12), (x, y + 21)], GREEN, 2); cv.line([(x - 12, y + 22), (x + 12, y + 22)], GREEN, 3)
    ph = 0.5 + 0.5 * math.sin(2 * math.pi * t * 3)           # the screen blinks like a heartbeat
    cv.ell(x, y - 4, 6, 6, GREEN + (int(80 + 140 * ph),)); cv.text(x, y + 52, "Этот ПК", 12, WHITE)
def button(cv, v, t, tint=GREEN, r=38):
    cv.glow(lambda d: d.ellipse(sc(CX - r - 4, CY - r - 4, CX + r + 4, CY + r + 4), outline=tint + (255,), width=5 * S), 8, 0.55 + 0.4 * v)
    cv.ell(CX, CY, r, r, (28, 32, 38, 230), outline=tint + (255,), w=3); cv.ell(CX, CY, r - 12, r - 12, (255, 255, 255, 14), outline=tint + (110,), w=1.5)
    cv.d.arc(sc(CX - 15, CY - 13, CX + 15, CY + 17), -50, 230, fill=tint + (255,), width=3 * S); cv.line([(CX, CY - 19), (CX, CY - 1)], tint, 3)
def hud(cv, v, t, name):
    cv.text(24, 22, name, 13, (255, 255, 255), True, "lm"); cv.text(W - 24, 22, f"↓ {mbps(v):4.1f} МБ/с   ↑ {mbps(v) * 0.12:3.1f} МБ/с", 13, (180, 255, 210), False, "rm")
def lock(cv, x, y, k=1.0, col=GOLD):
    cv.rr(x - 5 * k, y - 1 * k, x + 5 * k, y + 7 * k, 2 * k, col, outline=(120, 80, 10), w=0.8); cv.d.arc(sc(x - 3.4 * k, y - 7 * k, x + 3.4 * k, y + 2 * k), 180, 360, fill=col, width=int(1.8 * k * S))
    cv.ell(x, y + 3 * k, 1 * k, 1 * k, (110, 70, 10))
def face(cv, x, y, k, happy=True, blink=0.0):
    ey = 1.0 - clamp(blink)
    cv.ell(x - 3.4 * k, y - 1.5 * k, 1.5 * k, 1.8 * k * ey + 0.2, INK); cv.ell(x + 3.4 * k, y - 1.5 * k, 1.5 * k, 1.8 * k * ey + 0.2, INK)
    if happy: cv.d.arc(sc(x - 3 * k, y - 0.5 * k, x + 3 * k, y + 4.5 * k), 15, 165, fill=INK, width=int(1.2 * k * S))
    else: cv.ell(x, y + 3 * k, 1.2 * k, 1.5 * k, INK)
def stream(v, t, lanes_speed=1.0, base=4, extra=9, shift=0.0):
    """positions s in 0..1 of the packets of one lane: how many and how fast follow the live speed"""
    n = base + int(extra * v); out = []; flow = (t * (1.2 + 5.5 * v * v) * lanes_speed * 0.0)
    ph = (t * LOOP * (0.004 + 0.021 * v)) % 1.0
    for i in range(n):
        out.append(((i / n + ph * 1.0 + shift) % 1.0, i))
    return out
# the running phase is the integral of the speed so that packets never jump when the speed changes
_PH = {}
def phase(key, t, gain):
    if key not in _PH:
        acc = 0.0; arr = []
        for f in range(LOOP + 1): arr.append(acc); acc += gain * (0.004 + 0.021 * speed(f / LOOP) ** 1.1)
        _PH[key] = arr
    arr = _PH[key]; f = t * LOOP; i = int(f); return (arr[min(i, LOOP)] + (arr[min(i + 1, LOOP)] - arr[min(i, LOOP)]) * (f - i)) % 1.0
def packets(key, t, v, gain=1.0, base=4, extra=9, shift=0.0):
    n = base + int(extra * v); ph = phase(key, t, gain); return [(((i / n) + ph + shift) % 1.0, i) for i in range(n)]
def locked(s): return s > 0.5      # past the tunnel the packet is locked

# ---------------------------------------------------------------- 1. Postmen: letters with legs run over the hills
def scene_postmen(t):
    v = speed(t); cv = Cv((38, 44, 70), (28, 34, 52))
    for i in range(40): cv.ell((i * 97 + 13) % W, (i * 53) % 130 + 8, 1.2, 1.2, (255, 255, 255, 120 + int(100 * math.sin(t * 9 + i)) ))
    cv.ell(880, 52, 20, 20, (250, 240, 200)); cv.ell(889, 47, 17, 17, (38, 44, 70))
    for layer, (col, amp, yy) in enumerate([((30, 54, 62), 28, 200), ((26, 46, 54), 20, 225), ((22, 38, 46), 14, 255)]):
        pts = [(x, yy + amp * math.sin(x / 90 + layer * 2) + 8 * math.sin(x / 33)) for x in range(0, W + 20, 20)] + [(W, H), (0, H)]; cv.poly(pts, col)
    def road(x): return 205 + 14 * math.sin(x / 85) - 6 * math.sin(x / 31)
    cv.line([(x, road(x)) for x in range(LEFT, RIGHT, 6)], (70, 84, 78), 16); cv.line([(x, road(x) - 7) for x in range(LEFT, RIGHT, 6)], (110, 124, 110), 2)
    pc(cv, LEFT, 150, t); flag_nl(cv, RIGHT, 140, 24, t)
    for s, i in packets("a", t, v, 1.0, 3, 8):
        x = lerp(LEFT + 40, RIGHT - 40, s); y = road(x) - 20; bounce = abs(math.sin((t * LOOP * (0.25 + 0.5 * v) + i * 0.7))) * (4 + 5 * v)
        k = (0.8 + 0.2 * math.sin(i)) * 1.55; lk = locked(s)
        for leg in (-1, 1): cv.line([(x + leg * 5 * k, y + 8 * k - bounce), (x + leg * 6 * k + 3 * math.sin(t * 40 * (0.3 + v) + leg), y + 8 * k + 9)], (230, 230, 240), 2.4)
        cv.rr(x - 11 * k, y - 8 * k - bounce, x + 11 * k, y + 8 * k - bounce, 3, (252, 244, 220), outline=(120, 100, 70) if not lk else (200, 150, 30), w=1.2)
        cv.line([(x - 11 * k, y - 8 * k - bounce), (x, y + 1 * k - bounce), (x + 11 * k, y - 8 * k - bounce)], (190, 170, 130), 1.2)
        face(cv, x, y + 2 * k - bounce, 0.9 * k, True, blink=1.0 if (int(t * LOOP + i * 7) % 40) < 2 else 0)
        if lk: lock(cv, x + 12 * k * 0.8, y - 9 * k - bounce, 1.25)
    for s, i in packets("a2", t, v, 0.8, 1, 3, 0.37):     # small upload letters running back on the lower side of the road
        x = lerp(RIGHT - 40, LEFT + 40, s); y = road(x) + 7; cv.rr(x - 6, y - 5, x + 6, y + 5, 2, (220, 236, 255), outline=(100, 130, 160), w=1)
    cv.glow(lambda d: d.pieslice(sc(CX - 70, 130, CX + 70, 300), 180, 360, fill=(20, 24, 30, 255)), 0, 1)       # the arch of the tunnel in the hill
    cv.d.pieslice(sc(CX - 62, 160, CX + 62, 290), 180, 360, fill=(18, 22, 28)); cv.d.arc(sc(CX - 62, 160, CX + 62, 290), 180, 360, fill=GREEN, width=3 * S)
    button(cv, v, t, GREEN, 34); hud(cv, v, t, "Почтальоны"); return cv.out()

# ---------------------------------------------------------------- 2. Space mail: star-couriers fly between the planets
def scene_space(t):
    v = speed(t); cv = Cv((12, 14, 34), (24, 18, 52))
    for i in range(90):
        x = (i * 131 + 17) % W; y = (i * 71 + 5) % H; tw = 0.5 + 0.5 * math.sin(t * 10 + i * 1.3); cv.ell(x, y, 1 + (i % 3 == 0), 1 + (i % 3 == 0), (255, 255, 255, int(70 + 160 * tw)))
    cv.glow(lambda d: d.ellipse(sc(LEFT - 58, 150 - 58, LEFT + 58, 150 + 58), fill=(90, 150, 255, 110)), 12, 0.7)
    cv.ell(LEFT, 150, 54, 54, (60, 100, 190)); cv.ell(LEFT - 14, 138, 20, 12, (96, 150, 230, 160)); pc(cv, LEFT, 148, t)
    cv.glow(lambda d: d.ellipse(sc(RIGHT - 50, 140 - 50, RIGHT + 50, 140 + 50), fill=(255, 120, 200, 90)), 12, 0.6); cv.ell(RIGHT, 140, 46, 46, (150, 70, 170))
    cv.d.arc(sc(RIGHT - 80, 118, RIGHT + 80, 166), 200, 340, fill=(255, 200, 240, 200), width=3 * S); flag_nl(cv, RIGHT, 134, 22, t)
    def arc(s): return lerp(LEFT + 60, RIGHT - 60, s), 150 - 78 * math.sin(math.pi * s) ** 1.2
    cv.line([arc(s / 60) for s in range(61)], (255, 255, 255, 30), 1.5)
    for s, i in packets("b", t, v, 1.0, 3, 8):
        x, y = arc(s); tail = 18 + 90 * v; lk = locked(s); col = (255, 210, 90) if not lk else (120, 255, 190)
        pts = [arc(max(0, s - j * tail / 900)) for j in range(0, 10)]
        cv.glow(lambda d, pts=pts, col=col: d.line([(px * S, py * S) for px, py in pts], fill=col + (200,), width=7 * S), 4, 0.9)
        r = 14 + (i % 3) * 1.5; star = [(x + (r if k % 2 == 0 else r * 0.45) * math.cos(math.pi * k / 5 - math.pi / 2 + t * 6 * (i % 2 * 2 - 1) * 0.3), y + (r if k % 2 == 0 else r * 0.45) * math.sin(math.pi * k / 5 - math.pi / 2 + t * 6 * (i % 2 * 2 - 1) * 0.3)) for k in range(10)]
        cv.poly(star, col); face(cv, x, y + 1, 1.35, True);
        if lk: lock(cv, x + 12, y - 17, 1.2)
    cv.glow(lambda d: d.ellipse(sc(CX - 40, CY - 40, CX + 40, CY + 40), fill=(120, 255, 190, 70)), 14, 0.9)
    ux = CX + 60 * math.sin(t * 2 * math.pi); cv.ell(ux, 228 + 6 * math.sin(t * 12), 16, 5, (190, 200, 220)); cv.ell(ux, 222 + 6 * math.sin(t * 12), 8, 6, (120, 220, 255, 190)); cv.text(ux, 238 + 6 * math.sin(t * 12), "· · ·", 8, (255, 230, 120))
    button(cv, v, t, GREEN, 34); hud(cv, v, t, "Космическая почта"); return cv.out()

# ---------------------------------------------------------------- 3. Aquarium: fish swim through a glass pipe
def scene_sea(t):
    v = speed(t); cv = Cv((16, 52, 84), (8, 30, 56))
    for k in range(7):
        x0 = 120 + k * 150 + 30 * math.sin(t * 2 + k); cv.overlay(lambda d, x0=x0: d.polygon(sc(x0, 0, x0 + 40, 0, x0 + 130, H, x0 + 60, H), fill=(180, 230, 255, 14)))
    cv.poly([(0, 270)] + [(x, 262 + 8 * math.sin(x / 40)) for x in range(0, W + 20, 20)] + [(W, H), (0, H)], (24, 48, 50))
    for k in range(18):
        x = 30 + k * 62; hh = 18 + (k * 7) % 22; col = [(255, 120, 130), (255, 170, 90), (200, 120, 255)][k % 3]; sway = 3 * math.sin(t * 6 + k)
        cv.line([(x, 275), (x + sway, 275 - hh), (x + sway * 1.6, 275 - hh - 6)], col, 4); cv.ell(x + sway * 1.6, 275 - hh - 7, 4, 4, col)
    for i in range(26):
        bx = (i * 83) % W; by = (H - ((t * 240 * (0.25 + 0.5 * v) + i * 47) % (H + 20))); cv.ell(bx + 6 * math.sin(by / 20 + i), by, 2 + (i % 3), 2 + (i % 3), (220, 245, 255, 90), outline=(255, 255, 255, 140))
    cv.overlay(lambda d: d.rounded_rectangle(sc(LEFT + 60, 124, RIGHT - 60, 176), radius=26 * S, fill=(180, 225, 255, 26), outline=(200, 240, 255, 140), width=3 * S))
    pc(cv, LEFT, 150, t); flag_nl(cv, RIGHT, 140, 24, t)
    for s, i in packets("c", t, v, 1.0, 3, 8):
        x = lerp(LEFT + 70, RIGHT - 70, s); y = 150 + 9 * math.sin(s * 14 + i); lk = locked(s); col = (255, 170, 70) if not lk else (90, 235, 170); k = (0.85 + 0.15 * math.sin(i * 2)) * 1.35
        wag = math.sin(t * 60 * (0.4 + v) + i) * 4
        cv.poly([(x - 10 * k, y), (x - 20 * k, y - 8 * k + wag), (x - 20 * k, y + 8 * k + wag)], col); cv.ell(x, y, 13 * k, 9 * k, col)
        cv.ell(x + 6 * k, y - 2 * k, 3.2, 3.2, WHITE); cv.ell(x + 7 * k, y - 2 * k, 1.6, 1.6, INK); cv.d.arc(sc(x + 3 * k, y, x + 10 * k, y + 6 * k), 20, 160, fill=INK, width=int(1.2 * S))
        if lk: lock(cv, x - 2 * k, y - 11 * k, 1.1)
    for s, i in packets("c2", t, v, 0.7, 1, 3, 0.4):     # small upload fish back
        x = lerp(RIGHT - 70, LEFT + 70, s); y = 160 + 5 * math.sin(s * 11 + i); cv.ell(x, y, 7, 4.5, (255, 220, 120)); cv.poly([(x + 6, y), (x + 12, y - 4), (x + 12, y + 4)], (255, 220, 120))
    ox = CX; oy = 215 + 4 * math.sin(t * 7)     # a friendly octopus under the button waves at the speed
    cv.ell(ox, oy, 20, 17, (210, 90, 150)); face(cv, ox, oy + 1, 1.4, True)
    for j in range(5): ax = ox - 16 + j * 8; cv.line([(ax, oy + 12), (ax + 6 * math.sin(t * 14 + j), oy + 24), (ax - 5 * math.sin(t * 12 + j), oy + 33)], (210, 90, 150), 4)
    button(cv, v, t, GREEN, 34); hud(cv, v, t, "Аквариум"); return cv.out()

# ---------------------------------------------------------------- 4. The little train: a train of letter-wagons through the mountain
def scene_train(t):
    v = speed(t); cv = Cv((24, 30, 56), (40, 36, 66))
    for i in range(30): cv.ell((i * 113 + 9) % W, (i * 41) % 110 + 6, 1.2, 1.2, (255, 255, 255, 140))
    for col, amp, yy, ph in [((52, 52, 90), 70, 190, 0.0), ((38, 40, 72), 50, 215, 2.0)]:
        cv.poly([(0, H)] + [(x, yy - amp * (0.5 + 0.5 * math.sin(x / 140 + ph)) ) for x in range(0, W + 20, 20)] + [(W, H)], col)
    def track(x): return 210 + 5 * math.sin(x / 120)
    cv.line([(x, track(x) + 8) for x in range(LEFT - 20, RIGHT + 30, 8)], (90, 70, 60), 5)
    for x in range(LEFT - 10, RIGHT + 20, 14): cv.line([(x, track(x) + 4), (x, track(x) + 14)], (100, 78, 62), 3)
    cv.line([(x, track(x)) for x in range(LEFT - 20, RIGHT + 30, 8)], (190, 190, 205), 2.4)
    pc(cv, LEFT, 145, t); flag_nl(cv, RIGHT, 135, 24, t)
    n = 2 + int(5 * v); ph = phase("d", t, 0.55); head = lerp(LEFT + 330, RIGHT - 30, (ph * 1.0) % 1.0) if False else lerp(LEFT + 60, RIGHT + 40 + 7 * 40, (ph * 1.0) % 1.0)
    def draw_train(front, scale, col_cab, upload=False):
        for w in range(n):                                       # wagons behind the loco; past the mountain they carry a padlock
            x = front - (w + 1) * 36 * scale; y = track(x) - 14 * scale; lk = x > CX
            if x < LEFT - 20 or x > RIGHT + 20: continue
            cv.rr(x - 15 * scale, y - 11 * scale, x + 15 * scale, y + 9 * scale, 3, (255, 170, 80) if not lk else (90, 225, 160), outline=(40, 30, 20), w=1.2)
            for wx in (-8, 8): cv.ell(x + wx * scale, y + 12 * scale, 4 * scale, 4 * scale, (60, 60, 70), outline=(200, 200, 210), w=1);
            cv.d.rectangle(sc(x - 9 * scale, y - 7 * scale, x + 9 * scale, y - 1 * scale), fill=(255, 240, 200, 120));
            if lk: lock(cv, x, y - 3 * scale, 0.9 * scale)
        x = front; y = track(x) - 16 * scale
        if LEFT - 20 < x < RIGHT + 20:
            cv.rr(x - 17 * scale, y - 12 * scale, x + 19 * scale, y + 11 * scale, 4, col_cab, outline=(40, 30, 20), w=1.4); cv.rr(x - 8 * scale, y - 20 * scale, x + 4 * scale, y - 11 * scale, 2, (200, 60, 70))
            cv.rr(x + 8 * scale, y - 9 * scale, x + 18 * scale, y - 1 * scale, 2, (255, 240, 200)); face(cv, x - 4 * scale, y - 2 * scale, 1.1 * scale, True)
            for wx in (-9, 9): cv.ell(x + wx * scale, y + 13 * scale, 5 * scale, 5 * scale, (70, 70, 80), outline=(220, 220, 230), w=1); cv.line([(x + wx * scale, y + 13 * scale), (x + wx * scale + 3 * math.cos(t * 50 * (0.3 + v)), y + 13 * scale + 3 * math.sin(t * 50 * (0.3 + v)))], (220, 220, 230), 1.2)
            for k in range(7):                                    # smoke: more puffs when it runs fast
                a = (k / 7 + t * (2 + 6 * v)) % 1.0; cv.ell(x - 6 * scale - a * 60 * scale, y - 22 * scale - a * 28 * scale, (3 + 8 * a) * scale, (3 + 8 * a) * scale, (235, 235, 245, int(170 * (1 - a))))
    draw_train(head, 1.3, (70, 130, 220))
    hx = lerp(RIGHT - 40, LEFT + 40, (phase("d2", t, 0.4) * 1.0) % 1.0); y = track(hx) - 6; cv.rr(hx - 10, y - 6, hx + 10, y + 5, 2, (220, 236, 255), outline=(100, 130, 160), w=1); face(cv, hx, y - 1, 0.8, True)
    cv.d.pieslice(sc(CX - 76, 128, CX + 76, 290), 180, 360, fill=(22, 24, 38)); cv.d.arc(sc(CX - 76, 128, CX + 76, 290), 180, 360, fill=GREEN, width=3 * S)
    button(cv, v, t, GREEN, 30); hud(cv, v, t, "Паровозик"); return cv.out()

# ---------------------------------------------------------------- 5. The cipher machine: packets come in plain, get wrapped and padlocked
def scene_machine(t):
    v = speed(t); cv = Cv((44, 44, 52), (30, 31, 38))
    for x in range(0, W, 60): cv.line([(x, 0), (x, H)], (255, 255, 255, 10), 1)
    cv.rr(LEFT + 36, 168, RIGHT - 36, 188, 8, (60, 62, 72), outline=(100, 104, 118), w=1.5)
    off = (phase("e", t, 1.0) * 1100) % 22
    for x in range(int(LEFT + 40 - 22 + off), int(RIGHT - 40), 22): cv.line([(x, 170), (x - 6, 186)], (90, 94, 108), 2)
    pc(cv, LEFT, 140, t); flag_nl(cv, RIGHT, 130, 24, t)
    cv.rr(CX - 70, 62, CX + 70, 168, 12, (68, 72, 86), outline=GREEN + (255,), w=3)
    cv.rr(CX - 60, 128, CX + 60, 166, 8, (22, 24, 30)); cv.text(CX, 78, "ШИФРОМАШИНА", 11, (200, 255, 225), True)
    for gx, gy, gr, dirn in [(CX - 44, 100, 17, 1), (CX + 40, 104, 13, -1)]:
        a = t * 6.28 * (0.5 + 4.0 * v) * dirn
        for k in range(8): cv.line([(gx + gr * math.cos(a + k * math.pi / 4), gy + gr * math.sin(a + k * math.pi / 4)), (gx + (gr + 5) * math.cos(a + k * math.pi / 4), gy + (gr + 5) * math.sin(a + k * math.pi / 4))], (190, 195, 210), 4)
        cv.ell(gx, gy, gr, gr, (150, 156, 172), outline=(220, 224, 236), w=1.5); cv.ell(gx, gy, 5, 5, (50, 54, 66))
    for k in range(6):                                           # steam
        a = (k / 6 + t * (1.5 + 4 * v)) % 1.0; cv.overlay(lambda d, a=a: d.ellipse(sc(CX + 52 + a * 24 - (4 + 10 * a), 62 - a * 46 - (4 + 10 * a), CX + 52 + a * 24 + (4 + 10 * a), 62 - a * 46 + (4 + 10 * a)), fill=(240, 240, 250, int(150 * (1 - a)))))
    for s, i in packets("e", t, v, 1.0, 3, 8):
        x = lerp(LEFT + 50, RIGHT - 50, s); y = 160; lk = locked(s); wrap = clamp((s - 0.43) / 0.14)          # wrapped inside the machine
        hop = abs(math.sin(t * LOOP * (0.2 + 0.4 * v) + i)) * 3
        col = (225, 215, 190) if not lk else (120, 235, 175)
        if abs(s - 0.5) < 0.06: continue                         # inside the machine
        cv.rr(x - 17, y - 26 - hop, x + 17, y - 1 - hop, 6, col, outline=(70, 60, 40), w=1.4)
        if lk: cv.line([(x, y - 26 - hop), (x, y - 1 - hop)], (255, 80, 110), 3.4); cv.line([(x - 17, y - 14 - hop), (x + 17, y - 14 - hop)], (255, 80, 110), 3.4); lock(cv, x, y - 29 - hop, 1.3)
        face(cv, x, y - 11 - hop, 1.35, not (s < 0.46 and i % 3 == 0), blink=1.0 if (int(t * LOOP + i * 5) % 36) < 2 else 0)
    for s, i in packets("e2", t, v, 0.8, 1, 3, 0.41):
        x = lerp(RIGHT - 50, LEFT + 50, s); cv.rr(x - 6, 192, x + 6, 202, 2, (210, 226, 255), outline=(100, 130, 160), w=1)
    button(cv, v, t, GREEN, 30); hud(cv, v, t, "Шифромашина"); return cv.out()

SCENES = {"1-pochtalony": scene_postmen, "2-kosmos": scene_space, "3-akvarium": scene_sea, "4-parovozik": scene_train, "5-shifromashina": scene_machine}

def contact_sheet(fn, name):
    frames = [fn(k) for k in (0.02, 0.22, 0.5, 0.78)]; labels = ["тихо", "разгоняется", "быстро", "успокаивается"]
    sheet = Image.new("RGB", (W, H * 4 + 3 * 8), (14, 14, 16)); d = ImageDraw.Draw(sheet)
    for i, im in enumerate(frames):
        sheet.paste(im, (0, i * (H + 8))); d.text((W - 16, i * (H + 8) + H - 16), labels[i], font=ImageFont.truetype(FONT, 13), fill=(255, 255, 255), anchor="rm")
    return sheet

if __name__ == "__main__":
    import imageio.v2 as iio
    os.makedirs("out", exist_ok=True); which = [a for a in sys.argv[1:] if not a.startswith("--")] or list(SCENES)
    for name in which:
        fn = SCENES[name]; contact_sheet(fn, name).save(f"out/{name}.png")
        if "--sheets" not in sys.argv:
            frames = [fn(f / LOOP) for f in range(LOOP)]
            iio.mimsave(f"out/{name}.mp4", [__import__("numpy").asarray(f) for f in frames], fps=FPS, macro_block_size=2, quality=8)
            frames[0].save(f"out/{name}.gif", save_all=True, append_images=[f.convert("P", palette=Image.ADAPTIVE) for f in frames[1:]], duration=int(1000 / FPS), loop=0, optimize=False)
        print("done", name, flush=True)
