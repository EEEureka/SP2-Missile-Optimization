"""Soften the four strip rows of the original SP2 smoke atlas.

Usage: python soften_far_smoke.py ORIGINAL.png OUTPUT.png (requires Pillow).
The six detailed puff rows are copied pixel for pixel.
"""

import argparse

from PIL import Image, ImageChops, ImageFilter


TILE = 96
FRAMES = 8
STRIP_ROWS = 4
ROWS = 10


def stretch_cross_section(channel, scale):
    height = round(TILE * scale)
    stretched = channel.resize((TILE, height), Image.Resampling.BICUBIC)
    top = (height - TILE) // 2
    return stretched.crop((0, top, TILE, top + TILE))


def soften_channel(channel, age):
    body = channel.filter(ImageFilter.GaussianBlur(1.75 + 0.55 * (1 - age)))
    skirt = body.filter(ImageFilter.GaussianBlur(2.6))
    # The wider skirt fills in the fading sides. The body is slightly tighter so
    # the softened, color-corrected silhouette matches the detailed puffs at LOD.
    return Image.blend(stretch_cross_section(body, 0.905), stretch_cross_section(skirt, 1.01), 0.20)


def soften_tile(sprite, age):
    red, green, blue, source_alpha = sprite.split()
    alpha = soften_channel(source_alpha, age)
    weighted = [soften_channel(ImageChops.multiply(ch, source_alpha), age).get_flattened_data()
                for ch in (red, green, blue)]
    original = sprite.get_flattened_data()
    weight = sum(pixel[3] for pixel in original)
    fallback = [sum(pixel[c] * pixel[3] for pixel in original) / max(1, weight) for c in range(3)]

    # Preserve core opacity at the LOD transition while keeping the feathered sides visible.
    core = (20, TILE // 2 - 4, TILE - 20, TILE // 2 + 4)
    source_core = sum(source_alpha.crop(core).get_flattened_data())
    filtered_core = sum(alpha.crop(core).get_flattened_data())
    gain = min(1.08, 0.975 * source_core / max(1, filtered_core))
    pixels = []
    for i, density in enumerate(alpha.get_flattened_data()):
        x, y = i % TILE, i // TILE
        edge = min(x, y, TILE - 1 - x, TILE - 1 - y)
        t = max(0, min(1, (edge - 1) / 4))
        padding = t * t * (3 - 2 * t)
        rgb = [round((255 * ch[i] + 8 * color) / (density + 8)) for ch, color in zip(weighted, fallback)]
        opacity = min(1, density * gain / 255)
        # Lift the feathered shoulders more than the already dense centre.
        opacity *= 1 + 0.27 * (1 - opacity) ** 1.45
        pixels.append((*[min(255, value) for value in rgb], min(255, round(255 * opacity * padding))))

    result = Image.new("RGBA", sprite.size)
    result.putdata(pixels)
    return result


def bake(source, output):
    with Image.open(source) as image:
        atlas = image.convert("RGBA")
    if atlas.size != (TILE * FRAMES, TILE * ROWS):
        raise ValueError("Expected the SP2 smoke atlas with 8 frames and 10 rows of 96-pixel tiles")

    for row in range(STRIP_ROWS):
        for frame in range(FRAMES):
            x, y = frame * TILE, row * TILE
            tile = atlas.crop((x, y, x + TILE, y + TILE))
            atlas.paste(soften_tile(tile, frame / (FRAMES - 1)), (x, y))
    atlas.save(output, optimize=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source")
    parser.add_argument("output")
    args = parser.parse_args()
    bake(args.source, args.output)
