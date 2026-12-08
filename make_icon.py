# -*- coding: utf-8 -*-
"""Иконка для JarTool: лиловая банка-архив с кодом </> внутри.

Рисуется в 256x256 и сохраняется в .ico набором размеров,
чтобы Windows не мылила её в мелком виде (16/24/32/48/64/128/256).
"""

import os

from PIL import Image, ImageDraw, ImageFilter, ImageFont

ROOT = r"E:\Ilya-Agent\декомпилятор"
ICO = os.path.join(ROOT, "JarTool.ico")
PNG = os.path.join(ROOT, "icon_preview.png")

ФОН_ВЕРХ = (64, 50, 104)
ФОН_НИЗ = (24, 20, 32)
БАНКА = (168, 132, 246)
БАНКА_ТЕНЬ = (118, 88, 190)
КРЫШКА = (206, 178, 255)
БЛИК = (255, 255, 255)


def скруглённый(draw, box, radius, fill):
    draw.rounded_rectangle(box, radius=radius, fill=fill)


def фон():
    im = Image.new("RGBA", (256, 256), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    # градиентная подложка
    for y in range(256):
        t = y / 255.0
        r = round(ФОН_ВЕРХ[0] + (ФОН_НИЗ[0] - ФОН_ВЕРХ[0]) * t)
        g = round(ФОН_ВЕРХ[1] + (ФОН_НИЗ[1] - ФОН_ВЕРХ[1]) * t)
        b = round(ФОН_ВЕРХ[2] + (ФОН_НИЗ[2] - ФОН_ВЕРХ[2]) * t)
        d.line([(0, y), (255, y)], fill=(r, g, b, 255))

    # маска со скруглением
    маска = Image.new("L", (256, 256), 0)
    ImageDraw.Draw(маска).rounded_rectangle([8, 8, 247, 247], radius=54, fill=255)
    im.putalpha(маска)
    return im


def нарисовать():
    im = фон()
    d = ImageDraw.Draw(im)

    # ── банка: тень, тело, крышка ─────────────────────────────────────
    d.rounded_rectangle([66, 96, 190, 214], radius=30, fill=БАНКА_ТЕНЬ)
    d.rounded_rectangle([72, 88, 184, 208], radius=28, fill=БАНКА)

    # горло и крышка
    d.rounded_rectangle([86, 70, 170, 104], radius=14, fill=БАНКА_ТЕНЬ)
    d.rounded_rectangle([78, 54, 178, 88], radius=16, fill=КРЫШКА)
    # бороздки на крышке
    for x in range(92, 166, 14):
        d.line([(x, 60), (x, 82)], fill=БАНКА_ТЕНЬ, width=3)

    # тонкий блик у левого края — не мешает тексту
    d.rounded_rectangle([80, 110, 88, 190], radius=4, fill=(255, 255, 255, 55))
    d.rounded_rectangle([94, 110, 98, 146], radius=2, fill=(255, 255, 255, 35))

    # ── код </> внутри банки ─────────────────────────────────────────
    шрифт = None
    for путь in (r"C:\Windows\Fonts\arialbd.ttf", r"C:\Windows\Fonts\segoeuib.ttf",
                 r"C:\Windows\Fonts\consolab.ttf"):
        if os.path.exists(путь):
            try:
                шрифт = ImageFont.truetype(путь, 44)
                break
            except Exception:
                continue
    if шрифт is None:
        шрифт = ImageFont.load_default()

    текст = "</>"
    bbox = d.textbbox((0, 0), текст, font=шрифт)
    tw, th = bbox[2] - bbox[0], bbox[3] - bbox[1]
    # тень под текстом, чтобы читалось на любом фоне
    # текст строго по центру тела банки (72..184 по x, 88..208 по y)
    cx, cy = 128, 152
    d.text((cx - tw / 2 - bbox[0] + 2, cy - th / 2 - bbox[1] + 2), текст,
           font=шрифт, fill=(74, 46, 128, 220))
    d.text((cx - tw / 2 - bbox[0], cy - th / 2 - bbox[1]), текст,
           font=шрифт, fill=(255, 255, 255, 255))

    return im


def main():
    im = нарисовать()
    im.save(PNG)
    # мягкое свечение по контуру — «премиальнее» на панели задач
    im.save(ICO, format="ICO",
            sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
    print("иконка:", ICO, os.path.getsize(ICO), "байт")
    print("превью:", PNG)


if __name__ == "__main__":
    main()
