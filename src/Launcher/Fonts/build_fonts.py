"""从资源圆体生成启动器用的两个字重：python build_fonts.py <ResourceHanRoundedCN-VF.otf 的路径>

需要 fonttools。只留简体常用字、日文假名和常用汉字，缺的字由系统的微软雅黑补上。
资源圆体按 SIL OFL 1.1 分发（见 OFL.txt），这里是裁剪过的修改版，所以换了名字。
"""
import sys
from pathlib import Path

from fontTools.fontBuilder import FontBuilder
from fontTools.pens.cu2quPen import Cu2QuPen
from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.ttLib import TTFont

FAMILY = "AGA Launcher Rounded"
HERE = Path(__file__).parent


def charset():
    chars = {chr(c) for c in range(0x20, 0x7F)} | {chr(c) for c in range(0x3041, 0x3100)} | set("·—–‘’“”…‰※←↑→↓○●◎★☆♪①②③④⑤⑥⑦⑧⑨⑩　、。〈〉《》「」『』【】〔〕～！％（）＋，－．／：；＜＝＞？×÷°￥々")
    for high in range(0xB0, 0xF8):              # GB 2312 全部汉字
        for low in range(0xA1, 0xFF):
            try:
                chars.add(bytes((high, low)).decode("gb2312"))
            except UnicodeDecodeError:
                pass
    for high in range(0x88, 0x99):               # JIS 第一水准：任务名里会有日文原文
        for low in range(0x40, 0xFD):
            try:
                chars.add(bytes((high, low)).decode("shift_jis"))
            except UnicodeDecodeError:
                pass
    return chars


def build(source, weight, style):
    font = TTFont(source, lazy=True)
    cmap = font.getBestCmap()
    chars = {ord(c): cmap[ord(c)] for c in charset() if ord(c) in cmap}
    order = [".notdef", *sorted(set(chars.values()) - {".notdef"})]
    # 直接按指定粗细取轮廓，转成 TrueType：WPF 不认 CFF2
    shapes = font.getGlyphSet(location={"wght": weight, "ROND": 100})
    glyphs, widths = {}, {}
    for name in order:
        pen = TTGlyphPen(None)
        shapes[name].draw(Cu2QuPen(pen, max_err=1.2, reverse_direction=True))
        glyphs[name] = pen.glyph()
        widths[name] = round(shapes[name].width)
    out = FontBuilder(font["head"].unitsPerEm, isTTF=True)
    out.setupGlyphOrder(order)
    out.setupCharacterMap(chars)
    out.setupGlyf(glyphs)
    out.setupHorizontalMetrics({n: (widths[n], out.font["glyf"][n].xMin if out.font["glyf"][n].numberOfContours else 0) for n in order})
    up, down = font["hhea"].ascent, font["hhea"].descent
    out.setupHorizontalHeader(ascent=up, descent=down)
    out.setupOS2(usWeightClass=weight, sTypoAscender=up, sTypoDescender=down, sTypoLineGap=0, usWinAscent=up, usWinDescent=-down, fsSelection=0x40)
    out.setupPost(keepGlyphNames=False)
    old = font["name"]
    keep = {key: old.getDebugName(i) for key, i in (("copyright", 0), ("licenseDescription", 13), ("licenseInfoURL", 14)) if old.getDebugName(i)}
    full = f"{FAMILY} {style}"
    out.setupNameTable({**keep, "familyName": full, "styleName": "Regular", "uniqueFontIdentifier": full, "fullName": full, "psName": full.replace(" ", ""), "version": "Version 1.0", "typographicFamily": FAMILY, "typographicSubfamily": style})
    path = HERE / f"AGALauncherRounded-{style}.ttf"
    out.save(path)
    print(path.name, len(order), "个字形", path.stat().st_size >> 10, "KB")


for w, name in ((500, "Medium"), (800, "ExtraBold")):
    if len(sys.argv) < 3 or sys.argv[2] == name:
        build(sys.argv[1], w, name)
