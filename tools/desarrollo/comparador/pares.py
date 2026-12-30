#!/usr/bin/env python3
"""Arma pares de PDF ficticios con respuesta conocida para el comparador: el mismo texto hecho por programas distintos, y versiones con cambios sembrados.

Uso: pares.py CARPETA. Necesita LibreOffice, reportlab y PyMuPDF. Los que usan las pruebas están en tests/ThorPdf.Engine.Tests/Pares.
"""
import html, os, random, subprocess, sys, tempfile

out = os.path.abspath(sys.argv[1])
os.makedirs(out, exist_ok=True)
r = random.Random(20)
PALABRAS = ("contrato servicio cliente proveedor plazo monto pago factura entrega garantía responsabilidad cláusula obra equipo informe fecha parte acuerdo "
            "norma multa seguro oficina técnico revisión calidad proyecto etapa resultado mensual anual total parcial documentación administración especificaciones "
            "de la el en con por para según cada este dicha todo sobre entre").split()


def frase(n):
    return (" ".join(r.choice(PALABRAS) for _ in range(n)) + ".").capitalize()


def parrafo(n=4):
    return " ".join(frase(r.randint(8, 20)) for _ in range(n))


# ("h", título) · ("p", párrafo) · ("li", elemento) · ("t", filas) · ("salto",)
BASE = []
for n in range(1, 9):
    BASE.append(("h", f"{n}. Cláusula {['primera', 'segunda', 'tercera', 'cuarta', 'quinta', 'sexta', 'séptima', 'octava'][n - 1]}"))
    BASE += [("p", parrafo()) for _ in range(3)]
    if n in (2, 5):
        BASE += [("li", frase(9)) for _ in range(4)]
    if n in (3, 6):
        BASE.append(("t", [["Detalle", "Cantidad", "Valor"]] + [[f"Servicio {chr(64 + i)}{n}", str(i * 3), f"{i * 1250 + n:,}".replace(",", ".")] for i in range(1, 6)]))


def cambiada():
    """Seis cambios: una palabra, un importe, un párrafo nuevo, uno quitado, un elemento de lista y un párrafo que cambia de lugar."""
    doc = [list(b) for b in BASE]
    parrafos = [i for i, b in enumerate(doc) if b[0] == "p"]
    doc[parrafos[1]][1] = doc[parrafos[1]][1].replace(doc[parrafos[1]][1].split()[6], "PALABRANUEVA", 1)
    tabla = next(b for b in doc if b[0] == "t")
    tabla[1] = [list(f) for f in tabla[1]]
    tabla[1][3][2] = "9.999"
    lista = [i for i, b in enumerate(doc) if b[0] == "li"]
    doc[lista[2]][1] = "Elemento de lista escrito de nuevo por completo."
    movido = doc[parrafos[10]]
    quitado = doc[parrafos[14]]
    destino = doc[parrafos[19]]
    doc.remove(movido)
    doc.remove(quitado)
    doc.insert(doc.index(destino) + 1, movido)
    doc.insert(doc.index(doc[parrafos[4]]) + 1, ["p", "Este párrafo es nuevo y no estaba antes: agrega una condición sobre los plazos de entrega del servicio."])
    return doc


def como_html(doc):
    partes = []
    for b in doc:
        if b[0] == "h":
            partes.append(f"<h2>{html.escape(b[1])}</h2>")
        elif b[0] == "p":
            partes.append(f"<p>{html.escape(b[1])}</p>")
        elif b[0] == "li":
            partes.append(f"<ul><li>{html.escape(b[1])}</li></ul>")
        elif b[0] == "salto":
            partes.append('<p style="page-break-before: always"></p>')
        else:
            filas = "".join("<tr>" + "".join(f'<td style="width:160px">{html.escape(c)}</td>' for c in f) + "</tr>" for f in b[1])
            partes.append(f'<table border="1" cellspacing="0" cellpadding="4">{filas}</table>')
    return "\n".join(partes)


def libreoffice(doc, nombre, tam="11pt", margen="2.5cm", columnas=1, alinear="justify"):
    """Texto de OpenDocument, para tener encabezado, pie con número de página, columnas y guiones de corte."""
    def cuerpo():
        x = []
        for b in doc:
            if b[0] == "h":
                x.append(f'<text:h text:style-name="T" text:outline-level="1">{html.escape(b[1])}</text:h>')
            elif b[0] == "p":
                x.append(f'<text:p text:style-name="P">{html.escape(b[1])}</text:p>')
            elif b[0] == "li":
                x.append(f'<text:list text:style-name="L"><text:list-item><text:p text:style-name="P">{html.escape(b[1])}</text:p></text:list-item></text:list>')
            else:
                x.append('<table:table table:name="t"><table:table-column table:number-columns-repeated="3"/>' + "".join(
                    "<table:table-row>" + "".join(f'<table:table-cell table:style-name="C"><text:p>{html.escape(c)}</text:p></table:table-cell>' for c in f) + "</table:table-row>"
                    for f in b[1]) + "</table:table>")
        texto = "".join(x)
        return texto if columnas == 1 else f'<text:section text:style-name="S" text:name="s">{texto}</text:section>'

    fodt = f'''<?xml version="1.0" encoding="UTF-8"?>
<office:document xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" xmlns:style="urn:oasis:names:tc:opendocument:xmlns:style:1.0" xmlns:fo="urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0" xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0" office:version="1.3" office:mimetype="application/vnd.oasis.opendocument.text">
<office:styles><style:default-style style:family="paragraph"><style:paragraph-properties fo:hyphenation-ladder-count="no-limit"/><style:text-properties fo:font-size="{tam}" fo:language="es" fo:country="ES" fo:hyphenate="true" fo:hyphenation-remain-char-count="2" fo:hyphenation-push-char-count="2" style:font-name="Liberation Serif" fo:font-family="Liberation Serif"/></style:default-style></office:styles>
<office:automatic-styles>
<style:style style:name="P" style:family="paragraph"><style:paragraph-properties fo:text-align="{alinear}" fo:margin-bottom="0.25cm"/></style:style>
<style:style style:name="T" style:family="paragraph"><style:paragraph-properties fo:margin-top="0.4cm" fo:margin-bottom="0.2cm"/><style:text-properties fo:font-weight="bold" fo:font-size="14pt"/></style:style>
<style:style style:name="C" style:family="table-cell"><style:table-cell-properties fo:border="0.5pt solid #000000" fo:padding="0.1cm"/></style:style>
<style:style style:name="S" style:family="section"><style:section-properties><style:columns fo:column-count="{columnas}" fo:column-gap="0.8cm"/></style:section-properties></style:style>
<text:list-style style:name="L"><text:list-level-style-bullet text:level="1" text:bullet-char="•"><style:list-level-properties text:space-before="0.5cm" text:min-label-width="0.5cm"/></text:list-level-style-bullet></text:list-style>
<style:page-layout style:name="H"><style:page-layout-properties fo:page-width="21cm" fo:page-height="29.7cm" fo:margin="{margen}"/><style:header-style><style:header-footer-properties fo:min-height="0.8cm" fo:margin-bottom="0.3cm"/></style:header-style><style:footer-style><style:header-footer-properties fo:min-height="0.8cm" fo:margin-top="0.3cm"/></style:footer-style></style:page-layout>
</office:automatic-styles>
<office:master-styles><style:master-page style:name="Standard" style:page-layout-name="H"><style:header><text:p>Contrato de servicios · Ejemplo S.A.</text:p></style:header><style:footer><text:p>Página <text:page-number text:select-page="current"/> de <text:page-count/></text:p></style:footer></style:master-page></office:master-styles>
<office:body><office:text>{cuerpo()}</office:text></office:body></office:document>'''
    with tempfile.TemporaryDirectory() as d:
        ruta = os.path.join(d, nombre + ".fodt")
        open(ruta, "w", encoding="utf-8").write(fodt)
        subprocess.run(["soffice", "--headless", f"-env:UserInstallation=file://{d}/perfil", "--convert-to", "pdf", "--outdir", out, ruta], check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


def reportlab(doc, nombre):
    from reportlab.lib.pagesizes import A4
    from reportlab.lib.styles import ParagraphStyle
    from reportlab.pdfbase import pdfmetrics
    from reportlab.pdfbase.ttfonts import TTFont
    from reportlab.platypus import Paragraph, SimpleDocTemplate, Table
    pdfmetrics.registerFont(TTFont("Sans", "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf"))
    p = ParagraphStyle("p", fontName="Sans", fontSize=10, leading=13, spaceAfter=7)
    h = ParagraphStyle("h", parent=p, fontSize=13, leading=17, spaceBefore=8)
    li = ParagraphStyle("li", parent=p, leftIndent=18, bulletIndent=6)
    partes = []
    for b in doc:
        if b[0] == "t":
            t = Table(b[1], colWidths=[160, 90, 90])
            t.setStyle([("GRID", (0, 0), (-1, -1), 0.5, "#000000"), ("FONTNAME", (0, 0), (-1, -1), "Sans"), ("FONTSIZE", (0, 0), (-1, -1), 10)])
            partes.append(t)
        else:
            partes.append(Paragraph(html.escape(b[1]), {"h": h, "p": p, "li": li}[b[0]], bulletText="•" if b[0] == "li" else None))
    total = [0]

    def pie(c, d):
        c.setFont("Sans", 9)
        c.drawString(60, 810, "Contrato de servicios · Ejemplo S.A.")
        c.drawString(60, 30, f"Página {d.page} de {total[0]}")
        total[1:] = [d.page]
    import copy
    for _ in range(2):
        SimpleDocTemplate(os.path.join(out, nombre + ".pdf"), pagesize=A4, leftMargin=60, rightMargin=70, topMargin=62, bottomMargin=60).build(copy.deepcopy(partes), onFirstPage=pie, onLaterPages=pie)
        total[0] = total[-1]


def pymupdf(doc, nombre):
    import fitz
    total = 1
    for _ in range(2):
        story = fitz.Story(como_html(doc), user_css="body{font-family:sans-serif;font-size:10.5px} table{border-collapse:collapse} h2{font-size:14px}")
        ruta = os.path.join(out, nombre + ".pdf")
        w = fitz.DocumentWriter(ruta)
        seguir, n = 1, 0
        while seguir:
            n += 1
            d = w.begin_page(fitz.paper_rect("a4"))
            seguir, _x = story.place(fitz.Rect(55, 70, 545, 775))
            story.draw(d)
            for y, t in ((30, "Contrato de servicios · Ejemplo S.A."), (800, f"Página {n} de {total}")):
                s = fitz.Story(f"<p>{t}</p>")
                s.place(fitz.Rect(55, y, 545, y + 40))
                s.draw(d)
            w.end_page()
        w.close()
        total = n


otra = cambiada()
libreoffice(BASE, "base-libreoffice")
libreoffice(BASE, "base-otros-margenes", tam="12pt", margen="3cm", alinear="start")
libreoffice(BASE, "base-columnas", tam="10pt", columnas=2)
libreoffice(otra, "cambiada-libreoffice")
libreoffice(otra, "cambiada-columnas", tam="10pt", columnas=2)
reportlab(BASE, "base-reportlab")
reportlab(otra, "cambiada-reportlab")
pymupdf(BASE, "base-pymupdf")
