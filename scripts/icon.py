"""Create the application and installer icon."""
from pathlib import Path

from PIL import Image, ImageDraw

size = 512
image = Image.new("RGBA", (size, size))
draw = ImageDraw.Draw(image)
draw.rounded_rectangle((22, 22, 489, 489), radius=133, fill="#a8f4c6", outline="#d7ffe3", width=8)
draw.polygon([(280, 99), (145, 278), (237, 276), (217, 411), (370, 218), (274, 220)], fill="#123226")
path = Path(__file__).resolve().parents[1] / "native" / "HereSprint.ico"
image.save(path, sizes=[(16,16), (24,24), (32,32), (48,48), (64,64), (128,128), (256,256)])
