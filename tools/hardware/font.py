"""Выписывает контуры знаков Inter Display (SIL OFL) для темы «Железо»: python3 font.py <папка с InterDisplay-*.otf> <куда>.

Программа рисует буквы по этим контурам сама, поэтому шрифт не нужно ставить в Windows.
Строка: начертание, код знака, ширина, контур (M, L, C, Z). Единица — 1/1000 размера, y вниз."""
import sys
from fontTools.pens.basePen import BasePen
from fontTools.ttLib import TTFont

TEXT = ''.join(map(chr, range(32, 127))) + '«»°–—·×№…\u00a0Ёё' + ''.join(map(chr, range(0x410, 0x450)))


class Outline(BasePen):
    def __init__(self, glyphs, scale):
        super().__init__(glyphs)
        self.parts, self.scale = [], scale

    def put(self, letter, *points):
        self.parts.append(letter + ' '.join(f'{round(x * self.scale)} {round(-y * self.scale)}' for x, y in points))

    def _moveTo(self, p): self.put('M', p)
    def _lineTo(self, p): self.put('L', p)
    def _curveToOne(self, a, b, c): self.put('C', a, b, c)
    def _closePath(self): self.put('Z')


with open(f'{sys.argv[2]}/letters.txt', 'w', encoding='ascii', newline='\n') as out:
    for weight in ('Medium', 'SemiBold', 'Bold'):
        font = TTFont(f'{sys.argv[1]}/InterDisplay-{weight}.otf')
        glyphs, cmap, scale = font.getGlyphSet(), font.getBestCmap(), 1000 / font['head'].unitsPerEm
        for letter in TEXT:
            pen = Outline(glyphs, scale)
            glyph = glyphs[cmap[ord(letter)]]
            glyph.draw(pen)
            out.write(f'{weight}|{ord(letter)}|{round(glyph.width * scale)}|{",".join(pen.parts)}\n')
