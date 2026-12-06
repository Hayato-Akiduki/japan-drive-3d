"""
Natural Earth（1:50m、パブリックドメイン）の地図データから、オーストラリア・タスマニア・ニュージーランドの
海岸線と湖を取り出して JapanDrive/OceaniaGeo.cs（C# のデータ）を作る。

使い方:
  python -I tools/make-oceania-geo.py <Natural Earth を展開したフォルダ>
  （フォルダの中に ne_50m_land/ ne_50m_lakes/ がある）

- オーストラリア大陸とニュージーランドの島々は丸ごと使う（大陸の切り抜きは不要）。
- SoutheastAsiaGeo.cs の範囲（南緯11.5度以北）に収まるインドネシア・ニューギニアの島々は重複しないように除く。
"""
import importlib.util
import os
import sys

_spec = importlib.util.spec_from_file_location(
    'sea', os.path.join(os.path.dirname(os.path.abspath(__file__)), 'make-sea-geo.py'))
sea = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(sea)

LAT_MIN, LAT_MAX = -48.0, -10.0
LON_MIN, LON_MAX = 112.0, 179.5

LAKE_NAMES = {
    'Lake Eyre North': 'エア湖',
    'Lake Eyre South': 'エア湖',
    'Lake Torrens': 'トレンズ湖',
    'Lake Gairdner': 'ガードナー湖',
    'Lake Mackay': 'マッケイ湖',
    'Lake Frome': 'フローム湖',
    'Lake Argyle': 'アーガイル湖',
    'Lake Taupo': 'タウポ湖',
    'Lake Tekapo': 'テカポ湖',
    'Lake Pukaki': 'プカキ湖',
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


def in_sea_box(ring):
    x0, x1, y0, y1 = sea.bbox(ring)
    return 92.0 <= x0 and x1 <= 156.0 and -11.5 <= y0 and y1 <= 23.0


def main():
    if len(sys.argv) < 2:
        print(__doc__)
        sys.exit(1)
    src = sys.argv[1]
    land_rings = []
    for shape in sea.read_shp(os.path.join(src, 'ne_50m_land', 'ne_50m_land.shp')):
        for ring in shape:
            if len(ring) < 4 or signed_area(ring) > 0:
                continue
            x0, x1, y0, y1 = sea.bbox(ring)
            if inside(ring) and not in_sea_box(ring) and (x1 - x0) + (y1 - y0) >= 0.05:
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
        '// このファイルは tools/make-oceania-geo.py が作ったものです（手で書き換えないでください）。',
        '// 地図データ: Natural Earth 1:50m（パブリックドメイン） https://www.naturalearthdata.com/',
        '// 座標は 緯度×10000, 経度×10000 の整数を交互に並べたもの。',
        'namespace JapanDrive;',
        '',
        'internal static class OceaniaGeo',
        '{',
        '    /// <summary>オーストラリア・タスマニア・ニュージーランドの陸地。</summary>',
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
        '    /// <summary>オーストラリア・ニュージーランドの主な湖。</summary>',
        '    internal static readonly (string Name, int[] Points)[] Lakes =',
        '    {',
    ]
    for name, ring in lakes:
        out.append(f'        ("{name}", new int[] {{')
        sea.write_ints(out, sea.encode(ring), '            ')
        out.append('        }),')
    out += ['    };', '}', '']

    dst = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'JapanDrive', 'OceaniaGeo.cs')
    with open(dst, 'w', encoding='utf-8', newline='\r\n') as f:
        f.write('\n'.join(out))
    print(f'Oceania: land rings={len(land_rings)}, points={total}, lakes={len(lakes)}')


if __name__ == '__main__':
    main()
