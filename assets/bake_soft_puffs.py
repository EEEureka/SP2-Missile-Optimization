"""Pack the approved radial puff into the existing particle flipbook.

Usage: python bake_soft_puffs.py BASELINE_ATLAS.png V3_PUFF.png OUTPUT_ATLAS.png
"""

import argparse
import math

from PIL import Image, ImageChops, ImageFilter, ImageStat


TILE = 96
FRAMES = 8
STRIPS = 4
ROWS = 10


def pack(source, radial):
    if source.size != (FRAMES * TILE, ROWS * TILE) or radial.size != (512, 512):
        raise ValueError("Expected the 8 by 10 baseline atlas and the 512-pixel V3 puff")
    result = Image.new("RGBA", (source.width, source.height + TILE))
    result.paste(source, (0, 0))
    radial = radial.getchannel("A")
    radial_mass = ImageStat.Stat(radial).mean[0]
    for frame in range(FRAMES):
        # Preserve nozzle texture, then transition to the approved shape as smoke expands.
        t = min(1, frame / 3)
        t = t * t * (3 - 2 * t)
        detail = []
        for row in range(STRIPS, ROWS):
            x, y = frame * TILE, row * TILE
            tile = source.crop((x, y, x + TILE, y + TILE))
            alpha = tile.getchannel("A")
            old_mass = ImageStat.Stat(alpha).mean[0]
            # Match integrated coverage in the actual baseline atlas. Its mature cells
            # contain substantially less opacity than the flat disk in the design preview.
            width = min(TILE - 4, max(1, round(TILE * math.sqrt(old_mass / radial_mass))))
            new_alpha = Image.new("L", (TILE, TILE))
            offset = (TILE - width) // 2
            new_alpha.paste(radial.resize((width, width), Image.Resampling.LANCZOS), (offset, offset))
            tint = tuple(round(255 * ImageStat.Stat(ImageChops.multiply(channel, alpha)).mean[0] / old_mass)
                         for channel in tile.split()[:3])
            puff = Image.new("RGBA", tile.size, tint)
            puff.putalpha(new_alpha)
            puff = Image.blend(tile, puff, t)
            result.paste(puff, (x, y))
            detail.append(puff)

        # The standalone far sprite is used before several tiny puffs merge into a strip.
        # Blur premultiplied samples so the transparency gutter cannot produce a dark fringe.
        average = detail[0].convert("RGBa")
        for count, puff in enumerate(detail[1:], 2):
            average = Image.blend(average, puff.convert("RGBa"), 1 / count)
        distant = average.filter(ImageFilter.GaussianBlur(5)).convert("RGBA")
        result.paste(distant, (frame * TILE, ROWS * TILE))
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source")
    parser.add_argument("radial")
    parser.add_argument("output")
    args = parser.parse_args()
    with Image.open(args.source) as source, Image.open(args.radial) as radial:
        pack(source.convert("RGBA"), radial.convert("RGBA")).save(args.output, optimize=True)
