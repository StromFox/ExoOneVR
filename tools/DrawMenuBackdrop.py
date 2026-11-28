"""Render the original StromFox menu artwork. Requires NumPy and Pillow."""

from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFilter


width, height = 2560, 1440
rng = np.random.default_rng(712)
y, x = np.mgrid[0:height, 0:width].astype(np.float32)
x = (x - width * .65) / height
y = (y - height * .53) / height
radius = .343
distance = np.hypot(x, y)


def clouds(rows, cols):
    samples = Image.fromarray(rng.integers(0, 256, (rows, cols), dtype=np.uint8))
    return np.asarray(samples.resize((width, height), Image.Resampling.BICUBIC), dtype=np.float32) / 255


def layer(strength, rgb):
    return strength[..., None] * np.asarray(rgb, dtype=np.float32)


mist = np.exp(-((y - .27 * x + .08) / .32) ** 2 - (x / .97) ** 2)
mist *= .35 + .55 * clouds(7, 12) + .10 * clouds(38, 70)
background = layer(mist, (11, 21, 32))
background += layer(np.exp(-((y + .10 + .60 * x) / .25) ** 2 - (x / .63) ** 2), (8, 3, 13))

stars = Image.new('RGB', (width, height))
draw = ImageDraw.Draw(stars)
for _ in range(2050):
    sx, sy = int(rng.integers(width)), int(rng.integers(height))
    value = int(17 + 187 * rng.beta(.7, 4))
    spread = 1 if value > 118 else 0
    color = (int(value * .83), int(value * .92), value)
    draw.ellipse((sx - spread, sy - spread, sx + spread, sy + spread), fill=color)
background += np.asarray(stars.filter(ImageFilter.GaussianBlur(.55)), dtype=np.float32)

nz = np.sqrt(np.clip(1 - (distance / radius) ** 2, 0, 1))
light = np.clip((-.61 * x - .73 * y) / radius + .21 * nz, 0, 1)
eddies = .56 * clouds(11, 23) + .29 * clouds(31, 60) + .15 * clouds(94, 140)
lat = (y + .34 * x) / radius + .29 * (eddies - .5) + .09 * np.cos(3 * nz + 11 * x)
bands = .50 + .20 * np.sin(lat * 27) + .16 * np.sin(lat * 54 + 8 * eddies) + .14 * np.cos(lat * 107)
planet = layer(.10 + .60 * light ** .78, (47, 88, 121))
planet += layer(light ** 1.28 * np.clip(bands, 0, 1) * eddies, (180, 153, 122))
inner_rim = np.clip(1 - nz, 0, 1) ** 10 * light
planet += layer(inner_rim, (52, 109, 141))
edge = np.clip((radius - distance) * height + .5, 0, 1)
out = background * (1 - edge[..., None]) + planet * edge[..., None]
outer_rim = np.exp(-np.maximum(0, distance - radius) * 160) * (1 - edge) * light
out += layer(outer_rim, (48, 99, 125))

fade = np.clip((1 - (x / 1.16) ** 4) * (1 - (y / .61) ** 6), 0, 1)
out *= fade[..., None]
path = Path(__file__).resolve().parent.parent / 'assets' / 'MenuBackdrop.png'
path.parent.mkdir(exist_ok=True)
Image.fromarray(np.uint8(np.clip(out, 0, 255))).save(path, optimize=True)

# The opening shot frames the illuminated limb rather than the full menu planet.
limb_x = x + .13
limb_y = y - 1.01
limb_distance = np.hypot(limb_x, limb_y)
limb_radius = 1.12
height_from_limb = limb_distance - limb_radius
sunlight = .25 + .75 * np.exp(-((limb_x - .27) / .54) ** 2)
night = background * .48
across = np.exp(-((limb_x - .04) / .98) ** 4)
atmosphere = np.exp(-np.maximum(0, height_from_limb) * 53) * (height_from_limb > 0) * sunlight * across
night += layer(atmosphere, (21, 61, 85))
surface = .10 + .12 * eddies + .22 * np.exp(np.minimum(0, height_from_limb) * 15)
surface *= .53 + .47 * np.clip(bands + .26, 0, 1)
planet_night = layer(surface * sunlight, (22, 66, 89))
cover = np.clip(-height_from_limb * height + .5, 0, 1)
intro = night * (1 - cover[..., None]) + planet_night * cover[..., None]
rim = np.exp(-np.abs(height_from_limb) * 600) * sunlight * across
intro += layer(rim, (72, 151, 179))
halo = np.exp(-((limb_x - .27) / .063) ** 2 - (height_from_limb / .021) ** 2)
intro += layer(halo, (30, 70, 93))
intro *= fade[..., None]
Image.fromarray(np.uint8(np.clip(intro, 0, 255))).save(path.with_name('IntroBackdrop.png'), optimize=True)
