"""Prepare redistributable sample workpieces (CC0 bearing & QiVision-owned stamped-part).

Pass explicit local source directories via CLI arguments or environment variables;
no user-specific local paths or third-party proprietary fixtures are embedded here.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
import shutil
from pathlib import Path

from PIL import Image


def prepare_bearing(root: Path, bearing_src: Path) -> None:
    bearing = root / "samples" / "bearing"
    bearing.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(bearing_src / "bearing_roller_cc0.jpg", bearing / "reference.jpg")
    shutil.copyfile(bearing_src / "README.md", bearing / "PROVENANCE.md")

    bimg = Image.open(bearing / "reference.jpg")
    a = math.radians(8)
    c, s = math.cos(a), math.sin(a)
    cx, cy = bimg.width / 2, bimg.height / 2
    dx, dy = 4, 0
    coeff = (c, s, cx - c * (cx + dx) - s * (cy + dy), -s, c, cy + s * (cx + dx) - c * (cy + dy))
    bimg.transform(
        bimg.size,
        Image.Transform.AFFINE,
        coeff,
        Image.Resampling.BICUBIC,
        fillcolor=(160, 156, 140),
    ).save(bearing / "rotated-known.png")
    print("Prepared CC0 bearing sample:", bearing)


def prepare_stamped_part(root: Path, sdk_matching_dir: Path) -> None:
    out = root / "samples" / "stamped-part"
    out.mkdir(parents=True, exist_ok=True)
    template_src = sdk_matching_dir / "stamped-part-template.png"
    scene_src = sdk_matching_dir / "stamped-parts-scene.png"
    shutil.copyfile(template_src, out / "reference.png")
    shutil.copyfile(scene_src, out / "scene.png")
    shutil.copyfile(sdk_matching_dir / "NOTICE.md", out / "PROVENANCE.md")

    img = Image.open(out / "reference.png").convert("L")
    a = math.radians(15)
    c, s = math.cos(a), math.sin(a)
    sx, sy = 132.5, 66.5
    tx, ty = 328.0, 242.0
    coeff = (c, s, sx - c * tx - s * ty, -s, c, sy + s * tx - c * ty)
    img.transform(
        (646, 482),
        Image.Transform.AFFINE,
        coeff,
        Image.Resampling.BICUBIC,
        fillcolor=28,
    ).save(out / "rotated-known.png")
    Image.new("L", (646, 482), 28).save(out / "no-workpiece.png")

    manifest = {
        "schema": "flashmeasure.sample.v1",
        "description": "QiVision-owned real stamped-part captures supplied with pinned SDK",
        "redistribution": "Commercial redistribution cleared by installed SDK examples/data/matching/NOTICE.md. Keep PROVENANCE.md with images.",
        "reference": "reference.png",
        "retest": "rotated-known.png",
        "actualRepositioned": "scene.png",
        "failure": "no-workpiece.png",
        "width": img.width,
        "height": img.height,
        "source": "QiVision SDK 2.2.0 / examples/data/matching/stamped-part-template.png",
        "sourceSha256": hashlib.sha256(template_src.read_bytes()).hexdigest(),
        "sceneSha256": hashlib.sha256(scene_src.read_bytes()).hexdigest(),
        "transform": {
            "type": "rigid",
            "angleDegreesImageClockwise": 15,
            "referenceOriginX": sx,
            "referenceOriginY": sy,
            "targetOriginX": tx,
            "targetOriginY": ty,
            "interpolation": "bicubic",
            "note": "Image resampling retest only; scene.png is an independent real camera image.",
        },
        "suggestedTemplate": {"x": 25, "y": 28, "width": 215, "height": 77},
        "features": [
            {"name": "圆孔 1", "kind": "Circle", "centerX": 64, "centerY": 77, "radius": 7.5, "searchHalfWidth": 4},
            {"name": "圆孔 2", "kind": "Circle", "centerX": 98, "centerY": 57, "radius": 7, "searchHalfWidth": 4},
            {"name": "上边", "kind": "Line", "x1": 45, "y1": 35, "x2": 214, "y2": 35, "searchHalfWidth": 8},
            {"name": "下边", "kind": "Line", "x1": 45, "y1": 98, "x2": 213, "y2": 98, "searchHalfWidth": 8},
            {"name": "孔中心距", "kind": "Distance", "from": "圆孔 1", "to": "圆孔 2", "mode": "center-to-center"},
        ],
        "units": "px; no actual metrology calibration provided.",
    }
    for feat in manifest["features"]:
        if feat["kind"] == "Circle":
            x, y = feat["centerX"], feat["centerY"]
            feat["knownRetestCenterX"] = c * (x - sx) - s * (y - sy) + tx
            feat["knownRetestCenterY"] = s * (x - sx) + c * (y - sy) + ty
    (out / "sample.json").write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding="utf-8")
    print("Prepared default stamped-part sample:", out)


def main() -> None:
    parser = argparse.ArgumentParser(description="Prepare redistributable FlashMeasure sample workpieces.")
    parser.add_argument(
        "--bearing-dir",
        default=os.environ.get("FLASHMEASURE_BEARING_SRC", ""),
        help="Directory containing bearing_roller_cc0.jpg and README.md",
    )
    parser.add_argument(
        "--sdk-matching-dir",
        default=os.environ.get("FLASHMEASURE_SDK_MATCHING_DIR", ""),
        help="Directory containing stamped-part-template.png, stamped-parts-scene.png, and NOTICE.md",
    )
    args = parser.parse_args()
    root = Path.cwd()
    ran = False
    if args.bearing_dir:
        prepare_bearing(root, Path(args.bearing_dir))
        ran = True
    if args.sdk_matching_dir:
        prepare_stamped_part(root, Path(args.sdk_matching_dir))
        ran = True
    if not ran:
        parser.error("Provide --bearing-dir and/or --sdk-matching-dir (or set FLASHMEASURE_BEARING_SRC / FLASHMEASURE_SDK_MATCHING_DIR).")


if __name__ == "__main__":
    main()
