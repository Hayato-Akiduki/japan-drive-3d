"""
Natural Earth（1:50m、パブリックドメイン）の地図データから、ヨーロッパ（西欧・中欧・南欧・北欧・英国・アイルランド・アイスランド）の
海岸線と湖を取り出して JapanDrive/EuropeGeo.cs（C# のデータ）を作る。

使い方:
  python -I tools/make-europe-geo.py <Natural Earth を展開したフォルダ>
  （フォルダの中に ne_50m_land/ ne_50m_lakes/ がある）

- ユーラシア大陸は大きいので、ヨーロッパ側（北緯35.5〜72度・西経10.5〜東経29.5度）だけを切り抜く。
  東経20度以東・北緯41度以北は RussiaGeo.cs と自然につながる。
- アフリカ大陸や、すでに RussiaGeo.cs に含まれる島は重複しないように除く。
"""
import importlib.util
import os
import sys

_spec = importlib.util.spec_from_file_location(
    'sea', os.path.join(os.path.dirname(os.path.abspath(__file__)), 'make-sea-geo.py'))
sea = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(sea)

# 島を丸ごと使う範囲（アイスランド・アイルランド・英国・地中海の島々・北欧の島々）
LAT_MIN, LAT_MAX = 34.5, 72.0
LON_MIN, LON_MAX = -25.0, 30.0

# ユーラシア大陸を切り抜く四角（lat_min, lat_max, lon_min, lon_max）
CONTINENT_BOXES = [
    (35.5, 72.0, -10.5, 29.5),
]

# Natural Earth の英語名 → ゲーム内の湖の名前（RussiaGeo にある Lake Peipus / Lake Saimaa は除く）
LAKE_NAMES = {
    'Lake Geneva': 'レマン湖',
    'Bodensee': 'ボーデン湖',
    'Lake Balaton': 'バラトン湖',
    'Vänern': 'ヴェーネルン湖',
    'Vättern': 'ヴェッテルン湖',
    'Mälaren': 'メーラレン湖',
    'IJsselmeer': 'アイセル湖',
    'Lough Neagh': 'ネイ湖',
    'Inarijärvi': 'イナリ湖',
    'Päijänne': 'パイエンネ湖',
    'Oulujärvi': 'オウル湖',
    'Lake Skadar': 'シュコダル湖',
}


def signed_area(ring):
    a = 0.0
    for i in range(len(ring)):
        x0, y0 = ring[i - 1]
        x1, y1 = ring[i]
        a += x0 * y1 - x1 * y0
    return a / 2


def inside(ring):
    x0, x1, y0, y1 = sea.bbox(ring)
    return LON_MIN <= x0 and x1 <= LON_MAX and LAT_MIN <= y0 and y1 <= LAT_MAX


def in_russia_box(ring):
    x0, x1, y0, y1 = sea.bbox(ring)
    return 20.0 <= x0 and x1 <= 191.0 and 41.0 <= y0 and y1 <= 82.5


def main():
    if len(sys.argv) < 2:
        print(__doc__)
        sys.exit(1)
    src = sys.argv[1]
    land_rings = []
    for shape in sea.read_shp(os.path.join(src, 'ne_50m_land', 'ne_50m_land.shp')):
        for ring in shape:
            if len(ring) < 4:
                continue
            x0, x1, y0, y1 = sea.bbox(ring)
            if signed_area(ring) > 0:
                continue
            if x1 - x0 > 60 and y1 > 50:  # ユーラシア大陸のみ（アフリカは y1 < 40 なので除く）
                for box in CONTINENT_BOXES:
                    if sea.overlaps(ring, box):
                        part = sea.clip(sea.thin(ring, 0.01), *box)
                        if len(part) >= 3:
                            land_rings.append(part)
            elif inside(ring) and not in_russia_box(ring) and (x1 - x0) + (y1 - y0) >= 0.05:
                land_rings.append(sea.thin(ring, 0.01))

    lakes = []
    lake_shapes = sea.read_shp(os.path.join(src, 'ne_50m_lakes', 'ne_50m_lakes.shp'))
    lake_rows = sea.read_dbf(os.path.join(src, 'ne_50m_lakes', 'ne_50m_lakes.dbf'))
    for shape, row in zip(lake_shapes, lake_rows):
        name = LAKE_NAMES.get(row.get('name', ''))
        if not name:
            continue
        for ring in shape:
            if len(ring) >= 4 and inside(ring) and signed_area(ring) < 0:
                lakes.append((name, sea.thin(ring, 0.004)))

    out = [
        '// このファイルは tools/make-europe-geo.py が作ったものです（手で書き換えないでください）。',
        '// 地図データ: Natural Earth 1:50m（パブリックドメイン） https://www.naturalearthdata.com/',
        '// 座標は 緯度×10000, 経度×10000 の整数を交互に並べたもの。',
        'namespace JapanDrive;',
        '',
        'internal static class EuropeGeo',
        '{',
        '    /// <summary>ヨーロッパ（大陸部・英国・アイルランド・アイスランド・地中海と北欧の島々）の陸地。</summary>',
        '    internal static readonly int[][] Land =',
        '    {',
    ]
    total = 0
    for ring in land_rings:
        total += len(ring)
        out.append('        new int[] {')
        sea.write_ints(out, sea.encode(ring), '            ')
        out.append('        },')
    out += [
        '    };',
        '',
        '    /// <summary>大陸を切り抜いた四角の辺（ここに沿った線は海岸ではないので地図に描かない）。</summary>',
        '    internal static readonly double[] CutLats = { ' + ', '.join(sorted({repr(v) for b in CONTINENT_BOXES for v in b[:2]})) + ' };',
        '    internal static readonly double[] CutLons = { ' + ', '.join(sorted({repr(v) for b in CONTINENT_BOXES for v in b[2:]})) + ' };',
        '',
        '    /// <summary>ヨーロッパの主な湖。</summary>',
        '    internal static readonly (string Name, int[] Points)[] Lakes =',
        '    {',
    ]
    for name, ring in lakes:
        out.append(f'        ("{name}", new int[] {{')
        sea.write_ints(out, sea.encode(ring), '            ')
        out.append('        }),')
    out += ['    };', '}', '']

    dst = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'JapanDrive', 'EuropeGeo.cs')
    with open(dst, 'w', encoding='utf-8', newline='\r\n') as f:
        f.write('\n'.join(out))
    print(f'Europe: land rings={len(land_rings)}, points={total}, lakes={len(lakes)}')


if __name__ == '__main__':
    main()
