"""
Natural Earth（1:50m、パブリックドメイン）の地図データから、
残りの世界地域（インド・中東・中央アジア／アフリカ／中南米）の海岸線と湖を取り出して
以下の3つの C# データファイルを生成する。
  - JapanDrive/SouthAsiaMiddleEastGeo.cs
  - JapanDrive/AfricaGeo.cs
  - JapanDrive/LatinAmericaGeo.cs

使い方:
  python -I tools/make-world-rest-geo.py <Natural Earth を展開したフォルダ>
"""
import importlib.util
import os
import sys

_spec = importlib.util.spec_from_file_location(
    'sea', os.path.join(os.path.dirname(os.path.abspath(__file__)), 'make-sea-geo.py'))
sea = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(sea)


def signed_area(ring):
    a = 0.0
    for i in range(len(ring)):
        x0, y0 = ring[i - 1]
        x1, y1 = ring[i]
        a += x0 * y1 - x1 * y0
    return a / 2


def shift_americas(ring):
    return [(p[0] + 360.0 if p[0] < 0 else p[0], p[1]) for p in ring]


def write_geo(filename, class_name, summary, land_rings, cut_lats, cut_lons, lakes):
    out = [
        '// このファイルは tools/make-world-rest-geo.py が作ったものです（手で書き換えないでください）。',
        '// 地図データ: Natural Earth 1:50m（パブリックドメイン） https://www.naturalearthdata.com/',
        '// 座標は 緯度×10000, 経度×10000 の整数を交互に並べたもの（アメリカ大陸は連続経度 +360 度）。',
        'namespace JapanDrive;',
        '',
        f'internal static class {class_name}',
        '{',
        f'    /// <summary>{summary}の陸地。</summary>',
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
        '    internal static readonly double[] CutLats = { ' + ', '.join(sorted({repr(v) for v in cut_lats})) + ' };',
        '    internal static readonly double[] CutLons = { ' + ', '.join(sorted({repr(v) for v in cut_lons})) + ' };',
        '',
        f'    /// <summary>{summary}の主な湖。</summary>',
        '    internal static readonly (string Name, int[] Points)[] Lakes =',
        '    {',
    ]
    for name, ring in lakes:
        out.append(f'        ("{name}", new int[] {{')
        sea.write_ints(out, sea.encode(ring), '            ')
        out.append('        }),')
    out += ['    };', '}', '']

    dst = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'JapanDrive', filename)
    with open(dst, 'w', encoding='utf-8', newline='\r\n') as f:
        f.write('\n'.join(out))
    print(f'{class_name}: land rings={len(land_rings)}, points={total}, lakes={len(lakes)}')


def main():
    if len(sys.argv) < 2:
        print(__doc__)
        sys.exit(1)
    src = sys.argv[1]
    land_shapes = sea.read_shp(os.path.join(src, 'ne_50m_land', 'ne_50m_land.shp'))
    lake_shapes = sea.read_shp(os.path.join(src, 'ne_50m_lakes', 'ne_50m_lakes.shp'))
    lake_rows = sea.read_dbf(os.path.join(src, 'ne_50m_lakes', 'ne_50m_lakes.dbf'))

    # 1. 南アジア・中東・中央アジア
    sa_box = (5.0, 42.0, 26.0, 95.0)
    sa_land = []
    # 2. アフリカ
    af_box = (-35.5, 37.6, -18.0, 52.0)
    af_land = []
    # 3. 中南米（連続経度 +360）
    la_box = (-56.0, 16.0, 240.0, 327.0)
    la_land = []

    for shape in land_shapes:
        for ring in shape:
            if len(ring) < 4 or signed_area(ring) > 0:
                continue
            x0, x1, y0, y1 = sea.bbox(ring)
            # アフロ・ユーラシア大陸本体
            if x0 < 0 and x1 > 150 and y1 > 70 and y0 < -30:
                thinned = sea.thin(ring, 0.012)
                for target, box in ((sa_land, sa_box), (af_land, af_box)):
                    if sea.overlaps(thinned, box):
                        part = sea.clip(thinned, *box)
                        if len(part) >= 3:
                            target.append(part)
                continue
            # アメリカ大陸本体（北米＋中南米）
            if x0 < -150 and x1 > -40 and y1 > 65 and y0 < -50:
                shifted = shift_americas(sea.thin(ring, 0.012))
                if sea.overlaps(shifted, la_box):
                    part = sea.clip(shifted, *la_box)
                    if len(part) >= 3:
                        la_land.append(part)
                continue
            if (x1 - x0) + (y1 - y0) < 0.08:
                continue
            # 南アジア・中東の島（スリランカ・キプロス・ソコトラ島・バーレーン等。欧州/SEAと重複しない範囲）
            if 26.0 <= x0 and x1 <= 95.0 and 5.0 <= y0 and y1 <= 35.5:
                sa_land.append(sea.thin(ring, 0.01))
            # アフリカの島（マダガスカル・カナリア諸島・カーボベルデ・ザンジバル・コモロ等）
            elif -25.0 <= x0 and x1 <= 64.0 and -36.0 <= y0 and y1 <= 34.5:
                af_land.append(sea.thin(ring, 0.01))
            # 中南米の島（カリブ海・フエゴ島・チロエ島・フォークランド諸島・ガラパゴス諸島等）
            elif -118.0 <= x0 and x1 <= -34.0 and -56.0 <= y0 and y1 <= 24.0:
                # NorthAmericaGeo に含まれるバハ・カリフォルニア等の高緯度小島を避け、キューバ以南を含める
                if y1 <= 23.5 and x1 >= -92.0 or y1 <= 14.5:
                    la_land.append(shift_americas(sea.thin(ring, 0.01)))

    sa_lake_names = {
        'Dead Sea': '死海',
        'Lake Van': 'ヴァン湖',
        'Lake Urmia': 'オルーミーイェ湖',
        'Lake Tuz': 'トゥズ湖',
        'Lake Sevan': 'セヴァン湖',
        'Sea of Galilee': 'ガリラヤ湖',
        'Nam Co': 'ナムツォ湖',
    }
    af_lake_names = {
        'Lake Victoria': 'ヴィクトリア湖',
        'Lake Tanganyika': 'タンガニーカ湖',
        'Lake Malawi': 'マラウイ湖',
        'Lake Turkana': 'トゥルカナ湖',
        'Lake Albert': 'アルバート湖',
        'Lake Kivu': 'キヴ湖',
        'Lake Tana': 'タナ湖',
        'Lake Chad': 'チャド湖',
        'Lake Nasser': 'ナセル湖',
        'Lake Volta': 'ヴォルタ湖',
        'Lake Kariba': 'カリバ湖',
    }
    la_lake_names = {
        'Lago Titicaca': 'チチカカ湖',
        'Lago de Nicaragua': 'ニカラグア湖',
        'Lago de Managua': 'マナグア湖',
        'Lago Argentino': 'アルヘンティーノ湖',
        'Lago Buenos Aires': 'ブエノスアイレス湖',
        'Laguna Mar Chiquita': 'マル・チキータ湖',
        'Lago de Chapala': 'チャパラ湖',
        'Lagoa Mirim': 'ミリン湖',
    }

    sa_lakes, af_lakes, la_lakes = [], [], []
    for shape, row in zip(lake_shapes, lake_rows):
        raw_name = row.get('name', '')
        for ring in shape:
            if len(ring) < 4 or signed_area(ring) >= 0:
                continue
            if raw_name in sa_lake_names:
                sa_lakes.append((sa_lake_names[raw_name], sea.thin(ring, 0.005)))
            elif raw_name in af_lake_names:
                af_lakes.append((af_lake_names[raw_name], sea.thin(ring, 0.005)))
            elif raw_name in la_lake_names:
                la_lakes.append((la_lake_names[raw_name], shift_americas(sea.thin(ring, 0.005))))

    write_geo('SouthAsiaMiddleEastGeo.cs', 'SouthAsiaMiddleEastGeo', 'インド・中東・中央アジア',
              sa_land, sa_box[:2], sa_box[2:], sa_lakes)
    write_geo('AfricaGeo.cs', 'AfricaGeo', 'アフリカ',
              af_land, af_box[:2], af_box[2:], af_lakes)
    write_geo('LatinAmericaGeo.cs', 'LatinAmericaGeo', '中南米',
              la_land, la_box[:2], la_box[2:], la_lakes)


if __name__ == '__main__':
    main()
