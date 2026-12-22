"""Render the HereSprint mark for Windows, the app interface, and the README."""
from pathlib import Path

from PIL import Image, ImageDraw

size = 512
image = Image.new("RGBA", (size, size))
draw = ImageDraw.Draw(image)
draw.rounded_rectangle((12, 12, 499, 499), radius=132, fill="#142b27", outline="#47634e", width=9)
draw.rounded_rectangle((29, 29, 482, 482), radius=117, fill="#18342c")
draw.polygon([(291, 85), (113, 286), (236, 286), (205, 427), (400, 207), (271, 207)], fill="#8feab9")
draw.polygon([(291, 85), (113, 286), (236, 286), (319, 207), (271, 207)], fill="#c3ffda")
draw.polygon([(205, 427), (400, 207), (319, 207), (236, 286)], fill="#57cc99")
root = Path(__file__).resolve().parents[1]
image.save(root / "native/HereSprint.ico", sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
image.resize((256, 256), Image.Resampling.LANCZOS).save(root / "app/brand.png", optimize=True)
