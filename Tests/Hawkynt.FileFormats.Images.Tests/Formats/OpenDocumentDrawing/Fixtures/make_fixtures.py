"""Writes the drawings in this folder: each shows one group of things a page may have.

python make_fixtures.py [folder]

The pictures beside them are what LibreOffice makes of them; README.txt says how they come about.
"""
import base64
import io
import math
import os
import re
import sys
import zipfile
import zlib
import struct

HERE = sys.argv[1] if len(sys.argv) > 1 else os.path.dirname(os.path.abspath(__file__))
OASIS = 'urn:oasis:names:tc:opendocument:xmlns:'
SPACES = {
    'office': OASIS + 'office:1.0', 'style': OASIS + 'style:1.0', 'text': OASIS + 'text:1.0',
    'table': OASIS + 'table:1.0', 'draw': OASIS + 'drawing:1.0', 'fo': OASIS + 'xsl-fo-compatible:1.0',
    'svg': OASIS + 'svg-compatible:1.0', 'meta': OASIS + 'meta:1.0', 'xlink': 'http://www.w3.org/1999/xlink',
    'dc': 'http://purl.org/dc/elements/1.1/', 'loext': 'urn:org:documentfoundation:names:experimental:office:xmlns:loext:1.0'}
ODG = 'application/vnd.oasis.opendocument.graphics'
FONT = 'fo:font-family="Liberation Sans" fo:font-size="12pt" fo:color="#000000"'
BASE = ('<style:default-style style:family="graphic"><style:graphic-properties svg:stroke-color="#3465a4" draw:fill-color="#729fcf" fo:wrap-option="no-wrap"/>'
        f'<style:paragraph-properties style:tab-stop-distance="1.25cm"/><style:text-properties {FONT}/></style:default-style>'
        '<style:style style:name="base" style:family="graphic"><style:graphic-properties draw:stroke="none" draw:fill="none" '
        'fo:padding-top="0cm" fo:padding-bottom="0cm" fo:padding-left="0cm" fo:padding-right="0cm"/></style:style>')
WORDS = 'The quick brown fox jumps over the lazy dog and runs away'


class Sheet:
    """A page of 20 by 20 cm and the styles its shapes need."""

    def __init__(self):
        self.common, self.auto, self.body, self.count = BASE, '', '', 0

    def style(self, graphic='', paragraph='', text='', inside='', family='graphic', kind='graphic'):
        self.count += 1
        name = f's{self.count}'
        parent = ' style:parent-style-name="base"' if family == 'graphic' else ''
        own = f'<style:graphic-properties {graphic}/>' if family == 'graphic' else ''
        self.auto += (f'<style:style style:name="{name}" style:family="{family}"{parent}>{own}'
                      f'<style:paragraph-properties {paragraph}>{inside}</style:paragraph-properties><style:text-properties {text}/></style:style>')
        return name

    def shape(self, x, y, w, h, graphic='', inside='', kind='rect', more=''):
        self.body += (f'<draw:{kind} draw:style-name="{self.style(graphic)}" svg:x="{x}cm" svg:y="{y}cm" '
                      f'svg:width="{w}cm" svg:height="{h}cm" {more}>{inside}</draw:{kind}>')

    def line(self, x1, y1, x2, y2, graphic, kind='line', inside='', more=''):
        self.body += (f'<draw:{kind} draw:style-name="{self.style(graphic)}" svg:x1="{x1}cm" svg:y1="{y1}cm" '
                      f'svg:x2="{x2}cm" svg:y2="{y2}cm" {more}>{inside}</draw:{kind}>')

    def flat(self, version='1.3'):
        return self.wrap('office:document', f'<office:styles>{self.common}</office:styles><office:automatic-styles>{self.layout()}{self.auto}</office:automatic-styles>'
                         f'{self.masters()}{self.pages()}', f' office:mimetype="{ODG}"', version)

    def package(self, pictures=()):
        parts = [('content.xml', self.wrap('office:document-content', f'<office:automatic-styles>{self.auto}</office:automatic-styles>{self.pages()}')),
                 ('styles.xml', self.wrap('office:document-styles', f'<office:styles>{self.common}</office:styles><office:automatic-styles>{self.layout()}</office:automatic-styles>{self.masters()}')),
                 *pictures]
        return zipped(ODG, parts)

    def pages(self):
        pages = ''.join(f'<draw:page draw:name="{i}" draw:master-page-name="M">{body}</draw:page>' for i, body in enumerate(self.body.split('\f'), 1))
        return f'<office:body><office:drawing>{pages}</office:drawing></office:body>'

    @staticmethod
    def layout():
        return ('<style:page-layout style:name="P"><style:page-layout-properties fo:margin="0cm" fo:page-width="20cm" fo:page-height="20cm"/></style:page-layout>'
                '<style:style style:name="dp" style:family="drawing-page"/>')

    @staticmethod
    def masters():
        return '<office:master-styles><style:master-page style:name="M" style:page-layout-name="P" draw:style-name="dp"/></office:master-styles>'

    @staticmethod
    def wrap(root, inside, more='', version='1.3'):
        spaces = ' '.join(f'xmlns:{prefix}="{space}"' for prefix, space in SPACES.items())
        return f'<?xml version="1.0" encoding="UTF-8"?>\n<{root} {spaces} office:version="{version}"{more}>{inside}</{root}>'


def zipped(kind, parts, space=OASIS + 'manifest:1.0', manifest=None):
    entries = ''.join(f'<manifest:file-entry manifest:media-type="{"image/png" if name.endswith("png") else "text/xml"}" manifest:full-path="{name}"/>' for name, _ in parts)
    manifest = manifest or f'<manifest:manifest xmlns:manifest="{space}"><manifest:file-entry manifest:media-type="{kind}" manifest:full-path="/"/>{entries}</manifest:manifest>'
    data = io.BytesIO()
    with zipfile.ZipFile(data, 'w') as package:
        for name, content in [('mimetype', kind), *parts, ('META-INF/manifest.xml', manifest)]:
            entry = zipfile.ZipInfo(name, (1980, 1, 1, 0, 0, 0))
            entry.compress_type = zipfile.ZIP_STORED if name == 'mimetype' else zipfile.ZIP_DEFLATED
            package.writestr(entry, content)
    return data.getvalue()


def png(width, height, colour):
    rows = b''.join(b'\0' + b''.join(bytes(colour(x, y)) for x in range(width)) for y in range(height))
    chunk = lambda kind, data: struct.pack('>I', len(data)) + kind + data + struct.pack('>I', zlib.crc32(kind + data))
    return b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', width, height, 8, 2, 0, 0, 0)) + chunk(b'IDAT', zlib.compress(rows, 9)) + chunk(b'IEND', b'')


CHECKS = png(48, 32, lambda x, y: (x * 5, y * 8, 255 if (x // 8 + y // 8) % 2 else 40))
IMAGE = f'<draw:image><office:binary-data>{base64.b64encode(CHECKS).decode()}</office:binary-data></draw:image>'
paragraph = lambda text, style='': f'<text:p{f" text:style-name=%r" % style if style else ""}>{text}</text:p>'.replace("'", '"')


def save(name, content):
    with open(os.path.join(HERE, name), 'wb') as file:
        file.write(content if isinstance(content, bytes) else content.encode())


def gradients():
    sheet = Sheet()
    variants = ['', 'draw:angle="30deg"', 'draw:angle="300deg" draw:border="20%"', 'draw:cx="30%" draw:cy="70%" draw:border="10%" draw:angle="45deg"', 'draw:start-intensity="60%"']
    for row, kind in enumerate(('linear', 'axial', 'radial', 'ellipsoid', 'square', 'rectangular')):
        for column, variant in enumerate(variants):
            name = f'g{row}{column}'
            centre = '' if 'cx' in variant else 'draw:cx="50%" draw:cy="50%"'
            sheet.common += f'<draw:gradient draw:name="{name}" draw:style="{kind}" {centre} draw:start-color="#cc0000" draw:end-color="#ffff66" {variant}/>'
            sheet.shape(.5 + 3.9 * column, .5 + 3.2 * row, 3.5, 2.7, f'draw:fill="gradient" draw:fill-gradient-name="{name}"' + (' draw:gradient-step-count="6"' if column == 4 else ''),
                        kind='ellipse' if column == 2 else 'rect')
    return sheet


def fills():
    sheet = Sheet()
    sheet.shape(0, 0, 20, 20, 'draw:fill="solid" draw:fill-color="#dddddd"')
    for i, kind in enumerate(('linear', 'axial', 'radial', 'square')):
        sheet.common += f'<draw:opacity draw:name="o{i}" draw:style="{kind}" draw:cx="50%" draw:cy="50%" draw:start="100%" draw:end="0%" draw:angle="{20 * i}deg" draw:border="0%"/>'
        sheet.shape(.5 + 4.8 * i, .5, 4.3, 3, f'draw:fill="solid" draw:fill-color="#0000cc" draw:opacity-name="o{i}"')
    blue = 'draw:fill="solid" draw:fill-color="#99ccff"'
    shadow = 'draw:shadow="visible" draw:shadow-offset-x="0.3cm" draw:shadow-offset-y="0.2cm"'
    sheet.shape(.5, 4.2, 4.3, 3, 'draw:fill="solid" draw:fill-color="#0000cc" draw:opacity="40%" draw:stroke="solid" svg:stroke-width="0.3cm" svg:stroke-color="#cc0000" svg:stroke-opacity="50%"')
    sheet.shape(5.3, 4.2, 4.3, 3, f'{blue} {shadow} draw:shadow-color="#ff0000" draw:shadow-opacity="60%"')
    sheet.shape(10.1, 4.2, 4, 2.7, f'{blue} {shadow} draw:shadow-color="#000000" loext:shadow-blur="0.2cm"')
    sheet.shape(15.4, 4.5, 3.6, 2.4, f'{blue} loext:glow-radius="0.3cm" loext:glow-color="#ff0000"')
    for i, (kind, angle, distance, ground) in enumerate((('single', 0, .4, 0), ('single', 45, .4, 0), ('double', 30, .5, 0), ('triple', 0, .6, 0), ('single', 45, .3, 1), ('double', 45, .6, 1), ('triple', 15, .6, 1))):
        sheet.common += f'<draw:hatch draw:name="h{i}" draw:style="{kind}" draw:color="#006600" draw:distance="{distance}cm" draw:rotation="{angle}deg"/>'
        sheet.shape(.5 + 4.8 * (i % 4), 8 + 3.6 * (i // 4), 4.3, 3, f'draw:fill="hatch" draw:fill-hatch-name="h{i}" draw:fill-hatch-solid="{"true" if ground else "false"}" draw:fill-color="#ffeeaa"')
    sheet.shape(.5, 15.4, 4.3, 3, 'draw:fill="solid" draw:fill-color="#cc0000" loext:softedge-radius="0.3cm"')
    return sheet


def tiles():
    sheet = Sheet()
    sheet.common += f'<draw:fill-image draw:name="checks">{IMAGE[12:-13]}</draw:fill-image>'
    for i, variant in enumerate((
            'style:repeat="repeat"', 'style:repeat="no-repeat"', 'style:repeat="stretch"', 'style:repeat="repeat" draw:fill-image-width="0.7cm" draw:fill-image-height="0.5cm"',
            'style:repeat="repeat" draw:fill-image-width="25%" draw:fill-image-height="40%"', 'style:repeat="repeat" draw:fill-image-ref-point="top-left"',
            'style:repeat="repeat" draw:fill-image-ref-point="bottom-right"', 'style:repeat="repeat" draw:fill-image-ref-point="top-left" draw:fill-image-ref-point-x="20%" draw:fill-image-ref-point-y="50%"',
            'style:repeat="repeat" draw:fill-image-ref-point="top-left" draw:tile-repeat-offset="50% horizontal"', 'style:repeat="repeat" draw:fill-image-ref-point="top-left" draw:tile-repeat-offset="30% vertical"',
            'style:repeat="no-repeat" draw:fill-image-ref-point="right" draw:fill-image-width="2cm" draw:fill-image-height="1cm"', 'style:repeat="repeat" draw:opacity="40%"',
            'style:repeat="no-repeat" draw:fill-image-ref-point="top-left" draw:fill-image-width="50%" draw:fill-image-height="50%"')):
        sheet.shape(.5 + 4.8 * (i % 4), .5 + 4 * (i // 4), 4.3, 3.2, f'draw:fill="bitmap" draw:fill-image-name="checks" {variant}', kind='ellipse' if i == 5 else 'rect')
    return sheet


def lines():
    sheet = Sheet()
    for name, box, path in (('arrow', '0 0 20 30', 'm10 0-10 30h20z'), ('disc', '0 0 200 200', 'M200 100A100 100 0 1 1 0 100A100 100 0 1 1 200 100z'), ('bar', '0 0 836 110', 'M0 0h836v110h-836z')):
        sheet.common += f'<draw:marker draw:name="{name}" svg:viewBox="{box}" svg:d="{path}"/>'
    dashes = ('draw:style="rect" draw:dots1="1" draw:dots1-length="0.5cm" draw:distance="0.2cm"', 'draw:style="rect" draw:dots1="2" draw:dots1-length="100%" draw:dots2="1" draw:dots2-length="300%" draw:distance="100%"',
              'draw:style="rect" draw:dots1="1" draw:distance="0.1cm"', 'draw:style="rect" draw:dots1="1" draw:dots1-length="200%" draw:distance="0.1cm"')
    for row, dash in enumerate(dashes):
        sheet.common += f'<draw:stroke-dash draw:name="d{row}" {dash}/>'
        for column, width in enumerate((.1, .2, .3)):
            sheet.line(.5 + 6.5 * column, .7 + .8 * row, 6 + 6.5 * column, .7 + .8 * row, f'draw:stroke="dash" draw:stroke-dash="d{row}" svg:stroke-width="{width}cm" svg:stroke-color="#000066"')
    for i, cap in enumerate(('butt', 'round', 'square')):
        sheet.line(1 + 6 * i, 5, 5 + 6 * i, 5, f'draw:stroke="solid" svg:stroke-width="0.4cm" svg:stroke-linecap="{cap}"')
    for i, join in enumerate(('miter', 'round', 'bevel', 'middle')):
        sheet.shape(1 + 4.6 * i, 6, 3, 2, f'draw:stroke="solid" svg:stroke-width="0.4cm" draw:stroke-linejoin="{join}"', kind='polyline', more='svg:viewBox="0 0 3000 2000" draw:points="0,2000 1000,0 2000,2000 2300,0 3000,100"')
    for row, (name, width, centred) in enumerate((('arrow', .4, 'false'), ('arrow', .8, 'true'), ('disc', .5, 'true'), ('disc', .5, 'false'), ('bar', .6, 'false'))):
        for column, stroke in enumerate((.1, .15, .2)):
            sheet.line(1 + 6.3 * column, 9.3 + row, 5.8 + 6.3 * column, 9.6 + row, f'draw:stroke="solid" svg:stroke-width="{stroke}cm" svg:stroke-color="#660000" draw:marker-start="{name}" draw:marker-start-width="{width}cm" '
                       f'draw:marker-start-center="{centred}" draw:marker-end="arrow" draw:marker-end-width="0.5cm"')
    for i, stroke in enumerate((.1, .15, .2)):
        sheet.shape(1 + 6 * i, 15, 5, 3, f'draw:stroke="solid" svg:stroke-width="{stroke}cm" draw:marker-start="arrow" draw:marker-start-width="0.8cm" draw:marker-end="arrow" draw:marker-end-width="0.5cm"',
                    kind='path', more='svg:viewBox="0 0 5000 3000" svg:d="M0 3000 C 0 0 2000 0 2500 1500 S 5000 3000 5000 0"')
    return sheet


def pictures():
    sheet = Sheet()
    for i, variant in enumerate((
            '', 'fo:clip="rect(0.2cm, 0.3cm, 0.1cm, 0.4cm)"', 'draw:luminance="30%"', 'draw:contrast="40%"', 'draw:gamma="200%"', 'draw:red="30%" draw:blue="-40%"', 'draw:color-mode="greyscale"',
            'draw:color-mode="mono"', 'draw:color-mode="watermark"', 'draw:image-opacity="40%"', 'style:mirror="horizontal"', 'draw:stroke="solid" svg:stroke-width="0.1cm" svg:stroke-color="#cc0000"')):
        sheet.shape(.5 + 4.8 * (i % 4), .5 + 3.3 * (i // 4), 4, 2.7, variant, IMAGE, 'frame')
    for variant, place in (('', 'rotate (0.5) translate (1cm 15.5cm)'), ('fo:clip="rect(0.2cm, 0.3cm, 0.1cm, 0.4cm)"', 'skewX (0.4) translate (8cm 13.5cm)'), ('style:mirror="horizontal"', 'rotate (-0.4) translate (15cm 13cm)')):
        sheet.body += f'<draw:frame draw:style-name="{sheet.style(variant)}" svg:width="4cm" svg:height="2.7cm" draw:transform="{place}">{IMAGE}</draw:frame>'
    return sheet


def measures():
    sheet = Sheet()
    sheet.common += '<draw:marker draw:name="arrow" svg:viewBox="0 0 20 30" svg:d="m10 0-10 30h20z"/>'
    look = 'draw:stroke="solid" draw:marker-start="arrow" draw:marker-start-width="0.2cm" draw:marker-end="arrow" draw:marker-end-width="0.2cm"'
    fields = paragraph('<text:measure text:kind="value">stale</text:measure><text:measure text:kind="unit">stale</text:measure>')
    for i, variant in enumerate((
            'draw:line-distance="0.8cm" draw:guide-overhang="0.2cm" draw:guide-distance="0.1cm" draw:show-unit="true"', 'draw:line-distance="-0.8cm" draw:unit="mm" draw:show-unit="true" draw:decimal-places="0"',
            'draw:line-distance="0.8cm" draw:measure-vertical-align="below"', 'draw:line-distance="0.8cm" draw:measure-align="left-outside"',
            'draw:line-distance="0.8cm" draw:start-guide="0.3cm" draw:end-guide="0.5cm"', 'draw:line-distance="0.8cm" draw:measure-align="right-outside" draw:parallel="true"')):
        x, y = 1 + 6.3 * (i % 3), 2 + 3 * (i // 3)
        sheet.line(x, y, x + 5, y + (i == 1), f'{look} {variant}', 'measure', fields)
    sheet.line(2, 8, 2, 12, f'{look} draw:line-distance="0.8cm" draw:show-unit="true"', 'measure')
    yellow = 'draw:stroke="solid" draw:fill="solid" draw:fill-color="#ffffcc"'
    sheet.shape(5, 8, 4, 2, yellow, paragraph('Caption'), 'caption', 'draw:caption-point-x="-1cm" draw:caption-point-y="3cm"')
    sheet.shape(12, 8, 4, 2, yellow, paragraph('Caption'), 'caption', 'draw:corner-radius="0.4cm" draw:caption-point-x="6cm" draw:caption-point-y="1cm"')
    for x, y, name in ((1, 13, 'A'), (7, 16, 'B'), (14, 13, 'C')):
        sheet.shape(x, y, 2.5, 1.5, yellow, paragraph(name), more=f'xml:id="{name}" draw:id="{name}"')
    arrow = 'draw:stroke="solid" draw:marker-end="arrow" draw:marker-end-width="0.3cm"'
    for kind, start, end, x1, y1, x2, y2 in (('standard', 'A2', 'B3', 2.25, 14.5, 7, 16.75), ('line', 'A1', 'C3', 3.5, 13.75, 14, 13.75), ('curve', 'B1', 'C2', 9.5, 16.75, 15.25, 14.5), ('lines', 'B0', 'C0', 8.25, 16, 15.25, 13)):
        sheet.line(x1, y1, x2, y2, arrow, 'connector', more=f'draw:type="{kind}" draw:start-shape="{start[0]}" draw:start-glue-point="{start[1]}" draw:end-shape="{end[0]}" draw:end-glue-point="{end[1]}"')
    for i, kind in enumerate(('standard', 'curve', 'line')):
        sheet.line(1 + 5 * i, 18, 5 + 5 * i, 19.5, arrow, 'connector', more=f'draw:type="{kind}"')
    return sheet


def box(sheet, x, y, w, h, inside, graphic=''):
    frame = 'draw:stroke="solid" fo:padding-top="0.1cm" fo:padding-bottom="0.1cm" fo:padding-left="0.1cm" fo:padding-right="0.1cm" ' + graphic
    sheet.shape(x, y, w, h, frame, f'<draw:text-box>{inside}</draw:text-box>', 'frame')


def text():
    sheet = Sheet()
    of = lambda paragraph='', text='', inside='': sheet.style(paragraph=paragraph, text=text, inside=inside, family='paragraph')
    for i, variant in enumerate((
            'fo:line-height="150%"', 'fo:line-height="70%"', 'fo:line-height="1cm"', 'style:line-height-at-least="1cm"', 'style:line-spacing="0.3cm"',
            'fo:margin-top="0.4cm" fo:margin-bottom="0.2cm" fo:margin-left="0.5cm" fo:margin-right="0.5cm" fo:text-indent="0.7cm"', 'fo:text-align="center"', 'fo:text-align="end"', 'fo:text-align="justify"',
            'fo:margin-left="1cm" fo:text-indent="-1cm"')):
        name = of(variant)
        box(sheet, .5 + 5 * (i % 4), .5 + 4 * (i // 4), 4.5, 3.6, paragraph(WORDS, name) + paragraph('Second paragraph', name))
    stops = '<style:tab-stops>' + ''.join(f'<style:tab-stop style:position="{at}cm" style:type="{kind}"/>' for at, kind in ((2, 'left'), (4, 'center'), (6, 'right'))) + '<style:tab-stop style:position="7cm" style:type="char" style:char=","/></style:tab-stops>'
    tab = '<text:tab/>'
    box(sheet, 10.5, 8.5, 9, 3, paragraph(tab.join(('a', 'b', 'centre', 'right', '3,14')), of(inside=stops)) + paragraph(tab.join('abcd')) + paragraph(f'long word{tab}y'))
    spans = ''
    for variant in ('fo:font-weight="bold"', 'fo:font-style="italic"', 'style:text-underline-style="solid"', 'style:text-underline-style="solid" style:text-underline-type="double"', 'style:text-line-through-style="solid"',
                    'style:text-position="super 58%"', 'style:text-position="-33% 58%"', 'fo:letter-spacing="0.1cm"', 'style:text-scale="150%"', 'fo:color="#cc0000" fo:background-color="#ffff00"', 'fo:text-transform="uppercase"',
                    'fo:font-variant="small-caps"', 'fo:text-shadow="1pt 1pt"', 'style:text-overline-style="solid"', 'fo:font-size="24pt"', 'fo:font-family="Liberation Serif"', 'fo:font-family="Liberation Mono"', 'fo:color="#0000cc" loext:opacity="40%"'):
        spans += f'<text:span text:style-name="{sheet.style(text=variant, family="text")}">Text</text:span> '
    box(sheet, .5, 12.5, 19, 3.5, paragraph(spans))
    for i, (down, across) in enumerate((('top', 'left'), ('middle', 'center'), ('bottom', 'right'))):
        sheet.shape(.5 + 5 * i, 16.5, 4.5, 3, f'draw:stroke="solid" draw:textarea-vertical-align="{down}" draw:textarea-horizontal-align="{across}" draw:auto-grow-height="false"', paragraph('Ag') + paragraph('longer line'))
    return sheet


def lists():
    sheet = Sheet()
    level = lambda depth, kind, more, place, text='': (f'<text:list-level-style-{kind} text:level="{depth}" {more}><style:list-level-properties {place}/><style:text-properties {text}/></text:list-level-style-{kind}>')
    sheet.auto += '<text:list-style style:name="LB">' + ''.join(level(i, 'bullet', f'text:bullet-char="{sign}"', f'text:space-before="{.6 * (i - 1)}cm" text:min-label-width="0.6cm"', 'fo:font-size="45%"') for i, sign in enumerate('●–●', 1)) + '</text:list-style>'
    sheet.auto += '<text:list-style style:name="LN">' + ''.join(level(i, 'number', f'style:num-format="{sign}" style:num-suffix="{after}"', f'text:space-before="{i - 1}cm" text:min-label-width="1cm"', 'fo:font-size="100%"') for i, (sign, after) in enumerate((('1', '.'), ('a', ')'), ('I', '.')), 1)) + '</text:list-style>'
    sheet.auto += '<text:list-style style:name="LS">' + level(1, 'number', 'style:num-format="i" style:num-prefix="(" style:num-suffix=")" text:start-value="4"', 'text:min-label-width="1.5cm" fo:text-align="end"', 'fo:color="#cc0000" fo:font-size="100%"') + '</text:list-style>'
    listed = lambda name, *items: f'<text:list{f" text:style-name={chr(34)}{name}{chr(34)}" if name else ""}>' + ''.join(f'<text:list-item>{item}</text:list-item>' for item in items) + '</text:list>'
    p = paragraph
    box(sheet, .5, .5, 9, 8, listed('LB', p('First ' + WORDS), p('Second') + listed('', p('Inner ' + WORDS), p('Inner two') + listed('', p('Third level')))))
    box(sheet, 10, .5, 9, 8, listed('LN', p('One'), p('Two') + listed('', p('Inner'), p('Inner') + listed('', p('Deep'), p('Deep'))), p('Three')))
    box(sheet, .5, 9, 9, 5, listed('LS', p('Four'), p('Five ' + WORDS), p('Six')))
    box(sheet, 10, 9, 9, 5, p('Plain') + listed('LB', p('a'), p('b')) + p('Plain') + listed('LN', p('c'), p('d')))
    return sheet


def custom_shapes():
    """One outline, mirrored and turned in every way, and one that formulas make."""
    sheet = Sheet()
    yellow = 'draw:stroke="solid" draw:fill="solid" draw:fill-color="#ffff99" draw:auto-grow-height="false"'
    for column, (across, down) in enumerate((('false', 'false'), ('true', 'false'), ('false', 'true'), ('true', 'true'))):
        for row, (turned, skewed) in enumerate(((0, 0), (30, 0), (90, 0), (0, 20))):
            place = (f'skewX ({math.radians(skewed)}) ' if skewed else '') + f'rotate ({math.radians(turned)}) translate ({1 + column * 4.8}cm {2.5 + row * 3.6}cm)'
            sheet.body += (f'<draw:custom-shape draw:style-name="{sheet.style(yellow)}" svg:width="3cm" svg:height="2cm" draw:transform="{place}">{paragraph("Ab")}'
                           f'<draw:enhanced-geometry svg:viewBox="0 0 1000 1000" draw:type="non-primitive" draw:text-areas="400 200 1000 1000" draw:mirror-horizontal="{across}" draw:mirror-vertical="{down}" '
                           'draw:enhanced-path="M 0 0 L 1000 0 1000 1000 0 1000 400 200 Z N"/></draw:custom-shape>')
    for i, amount in enumerate((3000, 7000, 10800)):
        sheet.shape(1 + 6 * i, 16.5, 4, 3, yellow.replace('ffff99', '99ddff'), paragraph('Ab') + f'<draw:enhanced-geometry svg:viewBox="0 0 21600 21600" draw:type="ring" draw:modifiers="{amount}" draw:text-areas="3200 3200 18400 18400" '
                    'draw:enhanced-path="U 10800 10800 10800 10800 0 360 Z U 10800 10800 ?f1 ?f1 0 360 N"><draw:equation draw:name="f0" draw:formula="$0"/>'
                    '<draw:equation draw:name="f1" draw:formula="if(10800-?f0 , 10800-?f0 , 0)"/></draw:enhanced-geometry>', 'custom-shape')
    return sheet


def table():
    sheet = Sheet()
    of = lambda graphic, paragraph: (sheet.style(paragraph=paragraph, family='table-cell'), sheet)[0]
    names = []
    for graphic, line in (('draw:fill="solid" draw:fill-color="#ffeecc"', 'fo:border="0.1cm solid #000000"'), ('draw:fill="none" draw:textarea-vertical-align="middle"', 'fo:border-left="0.1cm solid #cc0000" fo:border-bottom="0.05cm solid #0000cc" fo:text-align="center"'),
                          ('draw:fill="solid" draw:fill-color="#ccffcc" draw:textarea-vertical-align="bottom"', 'fo:border="0.1cm solid #006600"')):
        names.append(f'cell{len(names)}')
        sheet.auto += (f'<style:style style:name="{names[-1]}" style:family="table-cell"><loext:graphic-properties {graphic} fo:padding-top="0.1cm" fo:padding-bottom="0.1cm" fo:padding-left="0.1cm" fo:padding-right="0.1cm"/>'
                       f'<style:paragraph-properties {line}/><style:text-properties {FONT}/></style:style>')
    for kind, size, sizes in (('column', 'column-width', (4, 8, 6)), ('row', 'row-height', (3, 5, 4))):
        sheet.auto += ''.join(f'<style:style style:name="{kind}{i}" style:family="table-{kind}"><style:table-{kind}-properties style:{size}="{value}cm"/></style:style>' for i, value in enumerate(sizes))
    cell = lambda style, text, more='': f'<table:table-cell table:style-name="cell{style}" {more}>{paragraph(text)}</table:table-cell>'
    rows = (cell(0, 'a1') + cell(1, 'b1') + cell(2, 'c1'), cell(0, 'merged two', 'table:number-columns-spanned="2"') + '<table:covered-table-cell/>' + cell(1, WORDS), cell(2, 'x') + cell(0, 'y') + cell(1, 'z'))
    body = ''.join(f'<table:table-column table:style-name="column{i}"/>' for i in range(3)) + ''.join(f'<table:table-row table:style-name="row{i}">{row}</table:table-row>' for i, row in enumerate(rows))
    sheet.shape(1, 1, 18, 12, '', f'<table:table>{body}</table:table>', 'frame')
    return sheet


def two_pages(inside):
    sheet = Sheet()
    sheet.shape(2, 2, 16, 6, 'draw:fill="solid" draw:fill-color="#cc0000"')
    sheet.shape(4, 10, 6, 4, '', inside, 'frame')
    sheet.body += '\f'
    sheet.shape(2, 2, 16, 16, 'draw:fill="solid" draw:fill-color="#0000cc"', kind='ellipse')
    return sheet


def star_office():
    """The same things under the names StarOffice 6 had for them."""
    spaces = {'office': 'http://openoffice.org/2000/office', 'style': 'http://openoffice.org/2000/style', 'text': 'http://openoffice.org/2000/text', 'draw': 'http://openoffice.org/2000/drawing',
              'fo': 'http://www.w3.org/1999/XSL/Format', 'svg': 'http://www.w3.org/2000/svg', 'xlink': 'http://www.w3.org/1999/xlink'}
    root = lambda name, inside: (f'<?xml version="1.0" encoding="UTF-8"?>\n<!DOCTYPE office:{name} PUBLIC "-//OpenOffice.org//DTD OfficeDocument 1.0//EN" "office.dtd">\n<office:{name} '
                                 + ' '.join(f'xmlns:{prefix}="{space}"' for prefix, space in spaces.items()) + f' office:class="drawing" office:version="1.0">{inside}</office:{name}>')
    style = lambda name, more: f'<style:style style:name="{name}" style:family="graphics" style:parent-style-name="standard"><style:properties {more}/></style:style>'
    common = ('<draw:gradient draw:name="G" draw:style="linear" draw:start-color="#cc0000" draw:end-color="#ffff66" draw:start-intensity="100%" draw:end-intensity="100%" draw:angle="300" draw:border="0%"/>'
              '<draw:marker draw:name="arrow" svg:viewBox="0 0 20 30" svg:d="m10 0-10 30h20z"/>'
              '<style:default-style style:family="graphics"><style:properties fo:font-family="Liberation Sans" fo:font-size="24pt" fo:color="#000000"/></style:default-style>'
              '<style:style style:name="standard" style:family="graphics"><style:properties draw:stroke="solid" svg:stroke-width="0cm" svg:stroke-color="#000000" draw:fill="solid" draw:fill-color="#00b8ff" fo:text-align="center" '
              'draw:textarea-vertical-align="middle" fo:padding-top="0.125cm" fo:padding-bottom="0.125cm" fo:padding-left="0.25cm" fo:padding-right="0.25cm"/></style:style>')
    page = ('<style:page-master style:name="PM0"><style:properties fo:margin-top="0cm" fo:margin-bottom="0cm" fo:margin-left="0cm" fo:margin-right="0cm" fo:page-width="20cm" fo:page-height="20cm"/></style:page-master>'
            '<style:style style:name="dp1" style:family="drawing-page"><style:properties draw:background-size="border" draw:fill="none"/></style:style>')
    auto = (style('gr1', 'draw:fill="gradient" draw:fill-gradient-name="G"') + style('gr2', 'draw:transparency="60%"') + style('gr3', 'draw:stroke="none" draw:fill="none"')
            + style('gr4', 'svg:stroke-width="0.2cm" draw:fill="none" draw:marker-end="arrow" draw:marker-end-width="0.8cm"') + '<style:style style:name="P1" style:family="paragraph"><style:properties fo:text-align="center"/></style:style>'
            '<style:style style:name="T1" style:family="text"><style:properties fo:font-weight="bold" fo:color="#cc0000"/></style:style>')
    body = ('<draw:page draw:name="page1" draw:style-name="dp1" draw:master-page-name="Default">'
            '<draw:rect draw:style-name="gr1" svg:width="8cm" svg:height="5cm" svg:x="1cm" svg:y="1cm"/>'
            '<draw:ellipse draw:style-name="gr2" svg:width="8cm" svg:height="5cm" svg:x="6cm" svg:y="4cm"/>'
            f'<draw:rect draw:style-name="standard" svg:width="7cm" svg:height="3cm" svg:x="12cm" svg:y="1cm">{paragraph("Star<text:span text:style-name=%sT1%s>Office</text:span>" % (chr(34), chr(34)), "P1")}</draw:rect>'
            '<draw:image draw:style-name="gr3" svg:width="6cm" svg:height="4cm" svg:x="1cm" svg:y="11cm" xlink:href="#Pictures/checks.png" xlink:type="simple" xlink:show="embed" xlink:actuate="onLoad"/>'
            '<draw:line draw:style-name="gr4" svg:x1="9cm" svg:y1="11cm" svg:x2="18cm" svg:y2="18cm"/>'
            '</draw:page>')
    parts = [('content.xml', root('document-content', f'<office:automatic-styles>{auto}</office:automatic-styles><office:body>{body}</office:body>')),
             ('styles.xml', root('document-styles', f'<office:styles>{common}</office:styles><office:automatic-styles>{page}</office:automatic-styles><office:master-styles>'
                                 '<style:master-page style:name="Default" style:page-master-name="PM0" draw:style-name="dp1"/></office:master-styles>')), ('Pictures/checks.png', CHECKS)]
    return zipped('application/vnd.sun.xml.draw', parts, 'http://openoffice.org/2001/manifest')


for name, sheet in (('Gradients', gradients()), ('Fills', fills()), ('Tiles', tiles()), ('Lines', lines()), ('Pictures', pictures()), ('Measures', measures()), ('Text', text()), ('Lists', lists()), ('CustomShapes', custom_shapes()), ('Table', table())):
    save(name + '.fodg', sheet.flat())
save('TwoPages.fodg', two_pages(IMAGE).flat())
save('TwoPages.odg', two_pages('<draw:image xlink:href="Pictures/checks.png" xlink:type="simple"/>').package([('Pictures/checks.png', CHECKS)]))
save('StarOffice.sxd', star_office())

# A page with a scene in three dimensions only, and a small preview of it.
scene = Sheet()
scene.body = '<dr3d:scene xmlns:dr3d="%sdr3d:1.0" svg:x="2cm" svg:y="2cm" svg:width="8cm" svg:height="8cm"><dr3d:cube/></dr3d:scene>' % OASIS
save('Preview.odg', scene.package([('Thumbnails/thumbnail.png', png(16, 16, lambda x, y: (0, 160, 0) if x < 8 else (0, 0, 160)))]))

# What a drawing that was saved with a password looks like from outside.
locked = ('<manifest:manifest xmlns:manifest="%smanifest:1.0"><manifest:file-entry manifest:media-type="%s" manifest:full-path="/"/><manifest:file-entry manifest:media-type="text/xml" manifest:full-path="content.xml" manifest:size="9">'
          '<manifest:encryption-data manifest:checksum-type="urn:oasis:names:tc:opendocument:xmlns:manifest:1.0#sha256-1k" manifest:checksum="AAAA"/></manifest:file-entry></manifest:manifest>' % (OASIS, ODG))
save('Encrypted.odg', zipped(ODG, [('content.xml', bytes(range(200, 240)))], manifest=locked))
