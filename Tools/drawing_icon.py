import sys
from pathlib import Path
from PIL import Image, ImageDraw

# A folded blueprint sheet and the triangular set square used to draft it.
scale = 4
image = Image.new("RGBA", (256*scale, 256*scale))
draw = ImageDraw.Draw(image)
def polygon(points, color):
    draw.polygon([(x*scale, y*scale) for x, y in points], fill=color)
def line(points, color, width):
    draw.line([(x*scale, y*scale) for x, y in points], fill=color, width=width*scale)
polygon([(46,15),(153,15),(210,71),(210,224),(200,236),(46,236),(34,224),(34,27)], "#115A96")
polygon([(51,17),(152,17),(205,70),(205,215),(197,223),(51,223),(42,214),(42,27)], "#2C87CA")
polygon([(152,17),(205,70),(152,70)], "#93D8FC")
line([(60,46),(111,46)], "#C8EDFF",5)
line([(60,60),(92,60)], "#C8EDFF",5)
polygon([(61,191),(177,84),(177,191)], "#E6F7FF")
polygon([(108,171),(158,124),(158,171)], "#2C87CA")
for x in (91,109,127,145,163):
    line([(x,184),(x,190)], "#57A6DB",3)
out = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).resolve().parents[1] / "Source/DrawingTools.ico"
image.resize((256,256),Image.Resampling.LANCZOS).save(out, sizes=[(n,n) for n in (16,20,24,32,40,48,64,128,256)])
