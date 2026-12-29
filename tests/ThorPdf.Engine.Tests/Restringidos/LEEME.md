# PDF restringidos con otros programas

Ficticios y sin datos personales. Se abren con `abrir` (el de 256 bits, sin contraseña); la de permisos es `permisos`.

| Archivo | Origen | Lo que permite |
|---|---|---|
| `restringido-qpdf-40.pdf` | qpdf, RC4 de 40 bits (revisión 2) | Imprimir y copiar |
| `restringido-reportlab.pdf` | ReportLab, RC4 de 128 bits (revisión 3) | Imprimir, rellenar y reorganizar |
| `restringido-libreoffice.pdf` | LibreOffice Writer, con su opción de restringir permisos (revisión 3) | Imprimir, comentar y rellenar |
| `restringido-qpdf-128.pdf` | qpdf, AES-128 (revisión 4) | Imprimir y modificar |
| `restringido-pypdf.pdf` | pypdf, AES-256 (revisión 6) | Imprimir y copiar |
| `restringido-qpdf-256.pdf` | qpdf, AES-256 (revisión 6) | Copiar, rellenar y reorganizar |
