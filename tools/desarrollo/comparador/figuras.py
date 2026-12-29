#!/usr/bin/env python3
"""Arma PDF ficticios con figuras de respuesta conocida, para fijar desde qué diferencia una imagen «cambió».

Uso: figuras.py CARPETA. Necesita Pillow, reportlab y PyMuPDF. Los que usan las pruebas están en tests/ThorPdf.Engine.Tests/Pares.
Cada archivo trae las mismas ocho figuras, una por página y en el mismo orden:
  figuras-base        reportlab, JPEG de calidad 95 y dibujos vectoriales.
  figuras-iguales-1   lo mismo hecho por PyMuPDF: JPEG de calidad 60, en otro lugar y a otro tamaño.
  figuras-iguales-2   a la mitad de la resolución, en hojas carta y giradas con /Rotate.
  figuras-cambiadas   con un cambio en cada una, de grande a pequeño.
"""
import io, os, sys
import numpy as np
import pymupdf
from PIL import Image, ImageDraw, ImageFont
from reportlab.lib.utils import ImageReader
from reportlab.pdfgen import canvas

out = os.path.abspath(sys.argv[1])
os.makedirs(out, exist_ok=True)
LETRA = "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf"


def letra(n):
    return ImageFont.truetype(LETRA, n)


def foto(semilla):
    """Manchas suaves con grano: se comporta como una fotografía al comprimirla."""
    r = np.random.default_rng(semilla)
    capas = sum(np.asarray(Image.fromarray((r.random((n, n + 2, 3)) * 255).astype("uint8")).resize((450, 300), Image.BICUBIC), dtype=float) / (i + 1.5) for i, n in enumerate((4, 9, 24)))
    capas = (capas - capas.min()) / (capas.max() - capas.min()) * 255 + r.normal(0, 5, (300, 450, 1))
    return Image.fromarray(capas.clip(0, 255).astype("uint8"))


def logo(color):
    i = Image.new("RGB", (400, 400), "white")
    d = ImageDraw.Draw(i)
    d.ellipse((20, 20, 380, 380), fill=color)
    d.polygon([(200, 70), (310, 300), (90, 300)], fill="white")
    return i


def grafico(valores):
    i = Image.new("RGB", (900, 600), "white")
    d = ImageDraw.Draw(i)
    d.line((60, 20, 60, 540, 880, 540), fill="black", width=3)
    for n, v in enumerate(valores):
        d.rectangle((100 + n * 130, 540 - v * 5, 190 + n * 130, 540), fill="#2F6FE0")
        d.text((120 + n * 130, 550), str(v), fill="black", font=letra(30))
    return i


def escaneo(importe, firma, asunto):
    """Una hoja carta fotografiada, con letra de 11 puntos."""
    i = Image.new("RGB", (1240, 1754), (250, 249, 245))
    d = ImageDraw.Draw(i)
    for n in range(38):
        d.text((130, 130 + n * 38), f"{n + 1}. Renglon ficticio de {asunto} con el importe {1000 + n * 37 if n != 20 else importe} de ejemplo", fill=(40, 40, 45), font=letra(24))
    if firma:
        d.line([(750, 1650), (800, 1600), (840, 1665), (900, 1590), (930, 1650), (1010, 1620)], fill=(30, 40, 120), width=5)
    return i


def sello(fecha):
    i = Image.new("RGB", (700, 260), "white")
    d = ImageDraw.Draw(i)
    d.rounded_rectangle((8, 8, 692, 252), 30, outline="#B02020", width=9)
    d.text((60, 40), "APROBADO", fill="#B02020", font=letra(110))
    d.text((200, 180), fecha, fill="#B02020", font=letra(50))
    return i


def figuras(cambiadas):
    c = cambiadas
    return [foto(2 if c else 1), logo("#1F7A4D" if c else "#1F4D9A"), grafico([40, 72, 55, 90, 30, 64] if not c else [40, 72, 66, 90, 30, 64]), escaneo(1740, c, "una hoja escaneada"), sello("12-03-2026" if not c else "18-03-2026"),
            con_marca(foto(3)) if c else foto(3), escaneo(1740 if not c else 7140, True, "otra carta firmada, mas larga"), foto(4).transpose(Image.FLIP_LEFT_RIGHT) if c else foto(4)]


def con_marca(i):
    d = ImageDraw.Draw(i)
    d.ellipse((350, 210, 380, 240), fill="#E02020")
    return i


def bytes_de(i, calidad):
    b = io.BytesIO()
    i.save(b, "JPEG", quality=calidad)
    return b.getvalue()


def con_reportlab(nombre, imagenes):
    c = canvas.Canvas(os.path.join(out, nombre + ".pdf"), pagesize=(595, 842), invariant=1)
    for n, i in enumerate(imagenes):
        w = 595 if i.height == 1754 else 330
        h = w * i.height / i.width
        c.drawImage(ImageReader(io.BytesIO(bytes_de(i, 95))), 0 if w == 595 else 90, 0 if w == 595 else 400, w, h)
        if w != 595:
            c.drawString(90, 780, f"Figura {n + 1} del documento de ejemplo")
        c.showPage()
    c.save()


def con_pymupdf(nombre, imagenes, calidad, escala, hoja, girar, ancho):
    d = pymupdf.open()
    for n, i in enumerate(imagenes):
        i = i.resize((round(i.width * escala), round(i.height * escala)), Image.LANCZOS)
        w, h = hoja
        p = d.new_page(width=h if girar else w, height=w if girar else h)
        completa = abs(i.height / i.width - 1754 / 1240) < 0.01
        an = w if completa else ancho
        caja = (0, 0, an, h if completa else an * i.height / i.width)
        x, y = (0, 0) if completa else (140, 210)
        r = pymupdf.Rect(x, y, x + caja[2], y + caja[3])
        if girar:  # se dibuja acostado y la hoja lo endereza
            p.insert_image(pymupdf.Rect(r.y0, w - r.x1, r.y1, w - r.x0), stream=bytes_de(i, calidad), rotate=90)
            if not completa:
                p.insert_text((60, w - 90), f"Figura {n + 1} del documento de ejemplo", rotate=90)
            p.set_rotation(90)
        else:
            p.insert_image(r, stream=bytes_de(i, calidad), keep_proportion=False)
            if not completa:
                p.insert_text((90, 60), f"Figura {n + 1} del documento de ejemplo")
    d.save(os.path.join(out, nombre + ".pdf"), garbage=4, deflate=True, no_new_id=True)


con_reportlab("figuras-base", figuras(False))
con_pymupdf("figuras-iguales-1", figuras(False), 60, 1, (595, 842), False, 260)
con_pymupdf("figuras-iguales-2", figuras(False), 85, 0.5, (612, 792), True, 300)
con_reportlab("figuras-cambiadas", figuras(True))
