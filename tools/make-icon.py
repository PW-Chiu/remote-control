# 產生 App 圖示（macOS 風格：超橢圓圓角方塊 + 柔和漸層 + 單一簡潔圖案）
#   assets/app.ico        Windows 程式圖示（16~256 多尺寸）
#   assets/web-icon.png   iPad 主畫面圖示 180x180（滿版，iPadOS 會自己裁圓角）
#   assets/icon-1024.png  大圖（README / 預覽用）
# 用法：python tools/make-icon.py      需要 Pillow 和 numpy
import io, os, struct, sys
import numpy as np
from PIL import Image, ImageDraw, ImageFilter

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SS = 4  # 超取樣倍數

# 配色（莫蘭迪色系：低彩度、偏灰，低調內斂）
PALETTES = {
    'blue':  dict(bg=((150, 166, 184), (104, 121, 142)), card=((247, 245, 241), (229, 225, 218)), ink=(64, 70, 80), arrow=((205, 170, 150), (178, 138, 118)), shade=(40, 48, 62)),
    'sage':  dict(bg=((164, 176, 160), (116, 130, 114)), card=((248, 246, 240), (230, 227, 218)), ink=(66, 72, 66), arrow=((208, 176, 150), (180, 142, 118)), shade=(44, 52, 44)),
    'grey':  dict(bg=((176, 170, 164), (128, 122, 117)), card=((249, 247, 243), (231, 228, 222)), ink=(70, 68, 66), arrow=((150, 168, 184), (112, 130, 150)), shade=(52, 48, 46)),
    'slate': dict(bg=((112, 124, 140), (70, 80, 96)),    card=((242, 240, 236), (222, 219, 213)), ink=(58, 62, 72), arrow=((214, 188, 160), (186, 156, 128)), shade=(26, 30, 40)),
}
PAL = PALETTES['slate']



def lerp(a, b, t):
    return tuple(int(round(a[i] + (b[i] - a[i]) * t)) for i in range(len(a)))


def vgrad(w, h, top, bottom):
    t = np.linspace(0, 1, h)[:, None, None]
    a = np.array(top, float)[None, None, :]
    b = np.array(bottom, float)[None, None, :]
    arr = a + (b - a) * t
    arr = np.repeat(arr, w, axis=1)
    return Image.fromarray(arr.astype(np.uint8), 'RGBA' if len(top) == 4 else 'RGB')


def squircle_mask(size, inset, n=5.0):
    c = (size - 1) / 2.0
    r = size / 2.0 - inset
    y, x = np.mgrid[0:size, 0:size]
    d = (np.abs((x - c) / r) ** n + np.abs((y - c) / r) ** n)
    return Image.fromarray(((d <= 1.0) * 255).astype(np.uint8), 'L')


def glyph(S):
    """在 1024*SS 畫布上畫圖案（透明背景）：白色螢幕卡片 + 終端機提示字元 + 藍色游標箭頭"""
    k = S / 1024.0
    P = lambda *v: [x * k for x in v]
    layer = Image.new('RGBA', (S, S), (0, 0, 0, 0))

    # 卡片陰影
    sh = Image.new('L', (S, S), 0)
    ImageDraw.Draw(sh).rounded_rectangle(P(196, 292, 828, 744), radius=76 * k, fill=80)
    sh = sh.filter(ImageFilter.GaussianBlur(34 * k))
    layer.paste(Image.new('RGBA', (S, S), PAL['shade'] + (255,)), (0, 0), sh)

    # 白色卡片（微漸層）
    card = vgrad(S, S, PAL['card'][0] + (255,), PAL['card'][1] + (255,))
    m = Image.new('L', (S, S), 0)
    ImageDraw.Draw(m).rounded_rectangle(P(186, 250, 838, 722), radius=80 * k, fill=255)
    layer.paste(card, (0, 0), m)

    d = ImageDraw.Draw(layer)
    ink = PAL['ink'] + (255,)
    # 終端機提示字元 ›_
    w = 46 * k
    d.line(P(290, 380, 366, 440, 290, 500), fill=ink, width=int(w), joint='curve')
    for x, y in ((290, 380), (366, 440), (290, 500)):
        d.ellipse(P(x - 23, y - 23, x + 23, y + 23), fill=ink)
    d.rounded_rectangle(P(400, 480, 512, 526), radius=23 * k, fill=ink)

    # 游標箭頭：白邊 + 藍色漸層
    base = [(0, 0), (0, 330), (80, 254), (140, 370), (200, 340), (142, 226), (250, 220)]
    sc, ox, oy = 0.74, 612, 468
    pts = [(ox + x * sc, oy + y * sc) for x, y in base]
    cx, cy = ox + 90 * sc, oy + 170 * sc

    def grow(pts, g):
        out = []
        for x, y in pts:
            vx, vy = x - cx, y - cy
            L = (vx * vx + vy * vy) ** 0.5 or 1
            out.append((x + vx / L * g, y + vy / L * g))
        return out

    ash = Image.new('L', (S, S), 0)
    ImageDraw.Draw(ash).polygon([(x * k, (y + 18) * k) for x, y in grow(pts, 20)], fill=90)
    ash = ash.filter(ImageFilter.GaussianBlur(22 * k))
    layer.paste(Image.new('RGBA', (S, S), PAL['shade'] + (255,)), (0, 0), ash)

    om = Image.new('L', (S, S), 0)
    ImageDraw.Draw(om).polygon([(x * k, y * k) for x, y in grow(pts, 24)], fill=255)
    om = om.filter(ImageFilter.GaussianBlur(5 * k)).point(lambda v: 255 if v > 110 else int(v * 255 / 110))
    layer.paste(Image.new('RGBA', (S, S), (255, 255, 255, 255)), (0, 0), om)
    am = Image.new('L', (S, S), 0)
    ImageDraw.Draw(am).polygon([(x * k, y * k) for x, y in pts], fill=255)
    layer.paste(vgrad(S, S, PAL['arrow'][0] + (255,), PAL['arrow'][1] + (255,)), (0, 0), am)
    return layer


def background(S, inset):
    bg = vgrad(S, S, PAL['bg'][0] + (255,), PAL['bg'][1] + (255,))
    # 上方柔光
    hl = Image.new('L', (S, S), 0)
    ImageDraw.Draw(hl).ellipse((-0.3 * S, -0.9 * S, 1.3 * S, 0.42 * S), fill=22)
    hl = hl.filter(ImageFilter.GaussianBlur(S * 0.14))
    bg.paste(Image.new('RGBA', (S, S), (255, 255, 255, 255)), (0, 0), hl)
    if inset is None:
        return bg
    out = Image.new('RGBA', (S, S), (0, 0, 0, 0))
    out.paste(bg, (0, 0), squircle_mask(S, inset))
    return out


def render(fullbleed=False, inset=0.0, shadow=False):
    S = 1024 * SS
    img = Image.new('RGBA', (S, S), (0, 0, 0, 0))
    if shadow:
        m = squircle_mask(S, inset * SS).filter(ImageFilter.GaussianBlur(10 * SS))
        m = m.point(lambda v: v * 70 // 255)
        sh = Image.new('RGBA', (S, S), (0, 0, 0, 255))
        img.paste(sh, (0, int(10 * SS)), m)
    bg = background(S, None if fullbleed else inset * SS)
    img = Image.alpha_composite(img, bg)
    g = glyph(S)
    if not fullbleed:
        # 圖案依圓角方塊大小縮放置中
        f = (1024 - 2 * inset) / 1024.0
        gs = int(S * f)
        g = g.resize((gs, gs), Image.Resampling.LANCZOS)
        tmp = Image.new('RGBA', (S, S), (0, 0, 0, 0))
        tmp.paste(g, ((S - gs) // 2, (S - gs) // 2))
        g = tmp
        g.putalpha(Image.fromarray(np.minimum(np.array(g.getchannel('A')), np.array(squircle_mask(S, inset * SS)))))
    img = Image.alpha_composite(img, g)
    return img.resize((1024, 1024), Image.Resampling.LANCZOS)


def dib(im):
    w, h = im.size
    a = np.array(im.convert('RGBA'))
    bgra = a[::-1, :, [2, 1, 0, 3]].tobytes()
    stride = ((w + 31) // 32) * 4
    mask = bytearray(stride * h)
    for yy in range(h):
        row = a[h - 1 - yy]
        for x in range(w):
            if row[x, 3] == 0:
                mask[yy * stride + (x >> 3)] |= 0x80 >> (x & 7)
    hdr = struct.pack('<IiiHHIIiiII', 40, w, h * 2, 1, 32, 0, 0, 0, 0, 0, 0)
    return hdr + bgra + bytes(mask)


def write_ico(path, master, small):
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    frames = []
    for s in sizes:
        src = small if s <= 48 else master
        im = src.resize((s, s), Image.Resampling.LANCZOS)
        if s >= 256:
            b = io.BytesIO(); im.save(b, 'PNG'); frames.append(b.getvalue())
        else:
            frames.append(dib(im))
    out = struct.pack('<HHH', 0, 1, len(sizes))
    off = 6 + 16 * len(sizes)
    for s, f in zip(sizes, frames):
        out += struct.pack('<BBBBHHII', 0 if s >= 256 else s, 0 if s >= 256 else s, 0, 0, 1, 32, len(f), off)
        off += len(f)
    open(path, 'wb').write(out + b''.join(frames))


if __name__ == '__main__':
    assets = os.path.join(ROOT, 'assets')
    big = render(inset=100, shadow=True)          # macOS 規格：1024 畫布、824 圖身
    big.save(os.path.join(assets, 'icon-1024.png'))
    win = render(inset=24)                        # Windows 圖示：幾乎填滿
    win_small = render(inset=8)                   # 小尺寸：填滿，看得清楚
    write_ico(os.path.join(assets, 'app.ico'), win, win_small)
    render(fullbleed=True).convert('RGB').resize((180, 180), Image.Resampling.LANCZOS).save(os.path.join(assets, 'web-icon.png'))
    print('ok')
