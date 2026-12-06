import unittest
from pathlib import Path
from unittest.mock import patch

from PIL import Image, ImageDraw

import drawn_animation as animation
import fox_sheet


def original_cutout(tile, *, require_single=False, keep_opaque=False):
    tile, pixels, groups = animation.foreground(tile, keep_opaque=keep_opaque)
    subject = max(groups, key=lambda entry: len(entry[0]))
    _, bounds = subject
    if require_single and any(x1 <= bounds[0] or x0 >= bounds[2] or y1 <= bounds[1] or y0 >= bounds[3]
                             for _, (x0, y0, x1, y1) in animation.comparable_sprites(groups, .55)):
        raise animation.MultipleSprites("multiple sprites")
    return animation.isolate_sprite(tile, pixels, groups, subject)


class TransparentCutoutTests(unittest.TestCase):
    def test_alpha_edges_enclosed_holes_and_white_fur_match_original_pixels(self):
        tile = Image.new("RGBA", (64, 64), (130, 60, 150, 64))
        draw = ImageDraw.Draw(tile)
        draw.rectangle((15, 12, 45, 52), fill=(250, 250, 250, 255))
        draw.rectangle((20, 16, 40, 48), fill=(160, 70, 190, 128))
        draw.rectangle((25, 24, 32, 34), fill=(99, 77, 33, 127))
        expected = original_cutout(tile.copy(), keep_opaque=True, require_single=True)
        actual = animation.cutout(tile.copy(), keep_opaque=True, require_single=True)
        self.assertEqual(actual.tobytes(), expected.tobytes())

    def test_transparent_fast_path_still_rejects_empty_clipped_and_multiple_characters(self):
        cases = [Image.new("RGBA", (64, 64)), Image.new("RGBA", (64, 64)), Image.new("RGBA", (64, 64))]
        ImageDraw.Draw(cases[1]).rectangle((0, 8, 22, 40), fill="white")
        draw = ImageDraw.Draw(cases[2])
        draw.rectangle((8, 8, 23, 40), fill="white")
        draw.rectangle((36, 8, 51, 40), fill="white")
        for tile in cases:
            with self.subTest(tile=cases.index(tile)), self.assertRaises(animation.ArtError):
                animation.cutout(tile, keep_opaque=True, require_single=True)

    def test_complete_fox_atlas_matches_original_packing_byte_for_byte(self):
        raw = (Path(__file__).resolve().parents[1] / "Assets/Resources/DefaultForms/Fox.bytes").read_bytes()
        with patch.object(fox_sheet, "cutout", original_cutout):
            expected = fox_sheet.normalize_sheet(raw, fit_canvas=True)
        self.assertEqual(fox_sheet.normalize_sheet(raw, fit_canvas=True), expected)


if __name__ == "__main__":
    unittest.main()
