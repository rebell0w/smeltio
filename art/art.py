"""Draws the launcher's layers from pictures taken in the game.   python art.py [project]"""
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageEnhance, ImageFilter

HERE = Path(__file__).parent
GAME = Path(sys.argv[1] if len(sys.argv) > 1 else "C:/GameDev/SmokestackFrontier")
sys.path.insert(0, str(GAME / "tools"))
import covers  # the letters of the logo

BOX = (0, 285, 1416, 1125)  # the part of the picture that is the window, 1.2 pixels to one of the window's
SILO = 772                  # the rocket comes up from behind this line
TEXTURES = GAME / "src/main/resources/assets/smokestack/textures"


def frames():
    return [np.asarray(Image.open(GAME / f"run-promo/screenshots/launch_1{i}.png").convert("RGB")).astype(float) for i in range(6)]


def plate(all):
    """The works without the rocket: six moments of one launch, each used where nothing is in the way."""
    out = all[0].copy()
    left, right = 874, 1000
    t = np.linspace(0, 1, right - left)[None, :, None]
    a, b = (all[0][180:640, x:x + 6].mean(1, keepdims=True) for x in (left - 6, right))
    sky = a * (1 - t) + b * t
    out[180:497, left:right] = sky[:317]  # nothing but sky here
    out[497:612, 850:1010] = np.median(np.stack(all[3:]), 0)[497:612, 850:1010]
    # Through the tower too, wherever one of the moments shows it between two clumps of smoke.
    part, seen = out[497:600, left:right], sky[317:420]
    empty = (np.abs(np.stack([one[497:600, left:right] for one in all[2:]]) - seen).max(3) < 12).any(0)
    part[empty] = seen[empty]
    for y0, y1, x0, x1 in ((495, 514, 912, 937), (495, 505, 937, 960), (538, 595, 900, 940)):  # open air above the deck and between the two
        out[y0:y1, x0:x1] = sky[y0 - 180:y1 - 180, x0 - left:x1 - left]
    out[612:SILO + 10, 850:1010] = np.median(np.stack(all[2:]), 0)[612:SILO + 10, 850:1010]
    return out


def look(image):
    return ImageEnhance.Contrast(ImageEnhance.Color(image).enhance(1.14)).enhance(1.06)


def window(image):
    """The picture ends a little above the window's lower edge, which is behind the bar."""
    full = Image.new("RGB", (BOX[2] - BOX[0], BOX[3] - BOX[1]))
    full.paste(image.crop((BOX[0], BOX[1], BOX[2], min(BOX[3], image.height))))
    return full


def rocket(shot, clean):
    """The rocket and its fire, cut out by what is different from the empty sky."""
    x0, x1, y0, y1, nozzle = 893, 976, 184, 512, 404
    part, back = shot[y0:y1, x0:x1], clean[y0:y1, x0:x1]
    far = np.abs(part - back).max(2)
    body = far > 9
    for row in body[:nozzle - y0]:  # no holes between the first and the last
        hit = np.flatnonzero(row)
        if len(hit):
            row[hit[0]:hit[-1] + 1] = True
    alpha = np.where(body, 255, 0).astype(float)
    alpha[nozzle - y0:] = np.clip(far[nozzle - y0:] * 5 - 40, 0, 255)
    whole = look(Image.fromarray(part.astype(np.uint8))).convert("RGBA")
    whole.putalpha(Image.fromarray(alpha.astype(np.uint8)))
    cut = nozzle - y0
    return whole.crop((0, 0, x1 - x0, cut)), whole.crop((0, cut, x1 - x0, y1 - y0)), (x0, y0, nozzle)


def belt(k=4, cells=20):
    """A belt with goods on it that can run round for ever: twice the window's width would be waste, one round more is enough."""
    tile = Image.open(TEXTURES / "block/haul_belt_straight.png").convert("RGBA").crop((0, 0, 16, 16)).rotate(-90)
    side = Image.open(TEXTURES / "block/haul_belt_side.png").convert("RGBA").crop((0, 0, 16, 16))
    goods = ["motor", "board_fine", "small_engine", "logic_core", "light_frame", "cell", "plastic", "speed_module_1", "slug", "board_plain"]
    many = 37 + cells
    strip = Image.new("RGBA", (many * 16, 16))
    for i in range(many):
        strip.paste(tile, (i * 16, 0))
    strip = strip.resize((strip.width * k, 16 * k), Image.NEAREST)
    for i in range(many // 2 + 1):
        icon = Image.open(TEXTURES / f"item/{goods[i % (cells // 2)]}.png").convert("RGBA").crop((0, 0, 16, 16)).resize((13 * k, 13 * k), Image.NEAREST)
        at = (i * 32 * k + 9 * k, round(1.5 * k))
        dark = Image.new("RGBA", icon.size, (0, 0, 0, 150))
        strip.paste(dark, (at[0] + k // 2, at[1] + k), icon.getchannel("A"))
        strip.paste(icon, at, icon)
    return strip


def puffs():
    """Smoke as the game draws it: a few square clumps."""
    r = np.random.default_rng(5)
    y, x = np.mgrid[0:12, 0:12] - 5.5
    solid = np.hypot(x, y) + r.uniform(-1.6, 1.6, (12, 12)) < 5
    grey = 96 + r.integers(-1, 2, (6, 6)).repeat(2, 0).repeat(2, 1) * 16
    tint = np.dstack([grey * .98, grey * .96, grey * 1.04, solid * 255]).clip(0, 255).astype(np.uint8)
    return Image.fromarray(tint, "RGBA").resize((96, 96), Image.NEAREST)


if __name__ == "__main__":
    all = frames()
    clean = plate(all)
    window(look(Image.fromarray(clean.astype(np.uint8)))).save(HERE / "works.jpg", quality=94)
    body, fire, at = rocket(all[3], clean)
    body.save(HERE / "rocket.png", optimize=True)
    fire.save(HERE / "flame.png", optimize=True)
    # What stands in front of the silo: the chimney of the refinery.
    print("rocket at", [(at[0] - BOX[0]) / 1.2, (at[1] - BOX[1]) / 1.2, (at[2] - BOX[1]) / 1.2], "size", [v / 1.2 for v in body.size], [v / 1.2 for v in fire.size], "silo", (SILO - BOX[1]) / 1.2)
    belt().save(HERE / "belt.png", optimize=True)
    puffs().save(HERE / "puff.png", optimize=True)
    name = covers.word("MINECRAFTIO", covers.GOLD)
    print("name", name.size)
    covers.big(name, 12).save(HERE / "name.png", optimize=True)
    mark = covers.big(covers.word("M", covers.GOLD), 18)
    icon = Image.new("RGBA", (256, 256), (22, 30, 46, 255))
    icon.alpha_composite(mark, ((256 - mark.width) // 2, (256 - mark.height) // 2))
    icon.save(HERE / "icon.ico", sizes=[(256, 256), (48, 48), (32, 32), (16, 16)])
