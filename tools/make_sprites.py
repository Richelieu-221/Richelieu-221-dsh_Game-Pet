"""Draw the GamePet bee mascot sprites.

Run:  E:\\python\\python.exe tools\\make_sprites.py
Writes 256x256 transparent PNGs into dsh-game-pet/web/assets/.

Everything is drawn at 4x and downsampled, so the edges stay clean. Replace
this file (or just overwrite the PNGs) to change the pet's look; the native
shell downloads whatever `idle`/`blink`/`think`/`happy` names exist.
"""

from __future__ import annotations

import os

from PIL import Image, ImageDraw

SIZE = 256
SS = 4  # supersampling factor
W = SIZE * SS

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(os.path.dirname(HERE), "dsh-game-pet", "web", "assets")

BODY = (255, 197, 61, 255)
STRIPE = (43, 33, 24, 255)
EDGE = (176, 128, 8, 255)
WING = (255, 255, 255, 200)
WING_EDGE = (206, 168, 46, 255)
EYE = (36, 26, 16, 255)
CHEEK = (255, 138, 128, 110)

CX, CY, RX, RY = 0.5, 0.585, 0.285, 0.275
EYE_Y = 0.505
EYE_GAP = 0.082
EYE_R = 0.045
MOUTH_Y = 0.578
STRIPES = ((0.645, 0.050), (0.745, 0.050))


def px(v: float) -> float:
    return v * W


def body_box() -> list[float]:
    return [px(CX - RX), px(CY - RY), px(CX + RX), px(CY + RY)]


def rotated_ellipse(cx: float, cy: float, rx: float, ry: float, angle: float, fill, outline, width: int) -> Image.Image:
    layer = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    d = ImageDraw.Draw(layer)
    d.ellipse([px(cx - rx), px(cy - ry), px(cx + rx), px(cy + ry)], fill=fill, outline=outline, width=width)
    return layer.rotate(angle, resample=Image.BICUBIC, center=(px(cx), px(cy)))


def draw_wings(img: Image.Image) -> None:
    edge = max(2, int(0.0055 * W))
    for cx, cy, angle in ((0.258, 0.250, -38), (0.742, 0.250, 38)):
        img.alpha_composite(rotated_ellipse(cx, cy, 0.170, 0.078, angle, WING, WING_EDGE, edge))


def draw_antennae(img: Image.Image) -> None:
    layer = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    d = ImageDraw.Draw(layer)
    d.ellipse(body_box(), fill=(0, 0, 0, 0))
    width = max(3, int(0.0115 * W))
    for sx, sy, ox, oy in ((0.428, 0.352, -0.088, -0.176), (0.572, 0.352, 0.088, -0.176)):
        d.line([px(sx), px(sy), px(sx + ox), px(sy + oy)], fill=EDGE, width=width)
        r = px(0.019)
        cx, cy = px(sx + ox), px(sy + oy)
        d.ellipse([cx - r, cy - r, cx + r, cy + r], fill=STRIPE)
    img.alpha_composite(layer)


def draw_body(img: Image.Image) -> None:
    box = body_box()
    mask = Image.new("L", (W, W), 0)
    ImageDraw.Draw(mask).ellipse(box, fill=255)

    layer = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    ImageDraw.Draw(layer).ellipse(box, fill=BODY)

    stripes = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    sd = ImageDraw.Draw(stripes)
    for top, height in STRIPES:
        sd.rectangle([0, px(top), W, px(top + height)], fill=STRIPE)
    stripes.putalpha(Image.composite(stripes.getchannel("A"), Image.new("L", (W, W), 0), mask))
    layer = Image.alpha_composite(layer, stripes)

    gloss = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    ImageDraw.Draw(gloss).ellipse(
        [px(CX - 0.20), px(CY - 0.235), px(CX + 0.02), px(CY - 0.045)],
        fill=(255, 255, 255, 58),
    )
    gloss.putalpha(Image.composite(gloss.getchannel("A"), Image.new("L", (W, W), 0), mask))
    layer = Image.alpha_composite(layer, gloss)

    ImageDraw.Draw(layer).ellipse(box, outline=EDGE, width=max(3, int(0.007 * W)))
    img.alpha_composite(layer)


def draw_face(d: ImageDraw.ImageDraw, mood: str) -> None:
    width = max(3, int(0.0135 * W))

    if mood in ("blink", "happy"):
        for sign in (-1, 1):
            cx = px(CX + sign * EYE_GAP)
            cy = px(EYE_Y)
            sweep = px(0.044)
            if mood == "happy":
                d.arc([cx - sweep, cy - sweep, cx + sweep, cy + sweep * 0.85], 198, 342, fill=EYE, width=width)
            else:
                d.arc([cx - sweep, cy - sweep * 0.55, cx + sweep, cy + sweep * 0.75], 198, 342, fill=EYE, width=width)
    else:
        lx = 0.011 if mood == "think" else 0.0
        ly = -0.013 if mood == "think" else 0.0
        r = px(EYE_R)
        for sign in (-1, 1):
            cx = px(CX + sign * EYE_GAP + lx)
            cy = px(EYE_Y + ly)
            d.ellipse([cx - r, cy - r, cx + r, cy + r], fill=EYE)
            hr = r * 0.34
            hx = cx - r * 0.38
            hy = cy - r * 0.42
            d.ellipse([hx - hr, hy - hr, hx + hr, hy + hr], fill=(255, 255, 255, 235))

    if mood == "happy":
        for sign in (-1, 1):
            cx = px(CX + sign * 0.170)
            cy = px(EYE_Y + 0.062)
            rr = px(0.031)
            d.ellipse([cx - rr, cy - rr, cx + rr, cy + rr], fill=CHEEK)

    mx, my = px(CX), px(MOUTH_Y)
    if mood == "happy":
        d.arc([mx - px(0.055), my - px(0.048), mx + px(0.055), my + px(0.052)], 12, 168, fill=EYE, width=width)
    elif mood == "think":
        rr = px(0.016)
        d.ellipse([mx - rr, my - rr, mx + rr, my + rr], fill=EYE)
    else:
        d.arc([mx - px(0.042), my - px(0.026), mx + px(0.042), my + px(0.036)], 18, 162, fill=EYE, width=width)


def render(mood: str) -> Image.Image:
    img = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    draw_antennae(img)
    draw_wings(img)
    draw_body(img)
    draw_face(ImageDraw.Draw(img), mood)
    return img.resize((SIZE, SIZE), Image.LANCZOS)


def main() -> None:
    os.makedirs(OUT, exist_ok=True)
    frames = {}
    for mood in ("idle", "blink", "think", "happy"):
        image = render(mood)
        frames[mood] = image
        path = os.path.join(OUT, "pet-%s.png" % mood)
        image.save(path, "PNG", optimize=True)
        print("wrote", os.path.basename(path), os.path.getsize(path), "bytes")

    ico = os.path.join(OUT, "pet.ico")
    frames["idle"].save(ico, sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (256, 256)])
    print("wrote", os.path.basename(ico), os.path.getsize(ico), "bytes")


if __name__ == "__main__":
    main()
