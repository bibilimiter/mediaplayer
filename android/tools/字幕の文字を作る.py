"""字幕用の文字（app/src/main/assets/subtitle-jp.otf）を作る。
使い方: pip install fonttools ; python3 字幕の文字を作る.py NotoSansCJK-Bold.ttc subtitle-jp.otf
日本語の文字だけに減らし、名前を「MP Subtitle JP」に変える（Vlc.kt がこの名前で探す）。
"""
import sys
from fontTools import subset
from fontTools.ttLib import TTFont
f, out = sys.argv[1:3]
u=set()
for enc in ('cp932','euc_jis_2004','iso2022_jp_2004','shift_jis_2004'):
    for a in range(0x20,0x100):
        for b in [None]+list(range(0x40,0x100)):
            try: u|={ord(c) for c in bytes([a] if b is None else [a,b]).decode(enc)}
            except Exception: pass
for r in ((0x20,0x250),(0x370,0x530),(0x2000,0x2800),(0x3000,0x3400),(0xff00,0xfff0)): u|=set(range(*r))
o=subset.Options(); o.font_number=0; o.layout_features=['ccmp','locl','mark','mkmk','vert','vrt2']; o.hinting=False; o.desubroutinize=False; o.name_IDs=['*']
t=TTFont(f,fontNumber=0); s=subset.Subsetter(o); s.populate(unicodes=u); s.subset(t); 
for n in t['name'].names:
    if n.nameID in (1, 4, 16): n.string = 'MP Subtitle JP'
    if n.nameID == 6: n.string = 'MPSubtitleJP'
if 'CFF ' in t: t['CFF '].cff.topDictIndex[0].FamilyName = t['CFF '].cff.topDictIndex[0].FullName = 'MP Subtitle JP'
t.save(out); print(len(t.getGlyphOrder()))
