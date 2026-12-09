"""Genera src/PCHealth.App/Assets/pchealth.ico: el logotipo de la barra superior
(cuadro azul redondeado con el glifo de salud de Segoe MDL2 Assets) en todos los tamaños de Windows.

Uso: python build/make-icon.py   (necesita Pillow y la fuente Segoe MDL2 Assets de Windows)
"""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "src" / "PCHealth.App" / "Assets" / "pchealth.ico"
FONT = Path("C:/Windows/Fonts/segmdl2.ttf")
GLYPH = "\ue95e"  # corazón con pulso
TOP, BOTTOM = (0x18, 0x86, 0x8F), (0x0A, 0x5A, 0x62)  # degradado suave sobre el verde petróleo de la app (#0D6B73)
SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]


def draw(size: int) -> Image.Image:
    scale = 4  # se dibuja grande y se reduce: bordes suaves
    s = size * scale
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))

    # Degradado vertical recortado al cuadro redondeado.
    gradient = Image.new("RGBA", (s, s))
    gd = ImageDraw.Draw(gradient)
    for y in range(s):
        t = y / (s - 1)
        gd.line([(0, y), (s, y)], fill=tuple(round(a + (b - a) * t) for a, b in zip(TOP, BOTTOM)) + (255,))
    mask = Image.new("L", (s, s), 0)
    margin = s * (0.03 if size >= 32 else 0.0)
    ImageDraw.Draw(mask).rounded_rectangle([margin, margin, s - margin - 1, s - margin - 1], radius=s * 0.22, fill=255)
    img.paste(gradient, (0, 0), mask)

    # Glifo centrado; en tamaños pequeños, un poco más grande para que se lea.
    font = ImageFont.truetype(str(FONT), round(s * (0.66 if size <= 24 else 0.58)))
    d = ImageDraw.Draw(img)
    left, top, right, bottom = d.textbbox((0, 0), GLYPH, font=font)
    d.text(((s - (right - left)) / 2 - left, (s - (bottom - top)) / 2 - top), GLYPH, font=font, fill=(255, 255, 255, 255))
    return img.resize((size, size), Image.LANCZOS)


def main() -> None:
    OUT.parent.mkdir(parents=True, exist_ok=True)
    images = [draw(n) for n in SIZES]
    images[-1].save(OUT, format="ICO", sizes=[(n, n) for n in SIZES], append_images=images[:-1])
    print(f"{OUT} ({OUT.stat().st_size} bytes)")


if __name__ == "__main__":
    main()
