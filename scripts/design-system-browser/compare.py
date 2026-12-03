"""Compare matching viewport screenshots without accepting or updating baselines."""
import json
import sys
from pathlib import Path
from PIL import Image, ImageChops

before, after, out = map(Path, sys.argv[1:])
out.mkdir(parents=True, exist_ok=True)
old = {p.relative_to(before) for p in before.rglob("*.png")}
new = {p.relative_to(after) for p in after.rglob("*.png")}
rows = []
for name in sorted(old & new):
    with Image.open(before / name) as a, Image.open(after / name) as b:
        a, b = a.convert("RGB"), b.convert("RGB")
        if a.size != b.size:
            rows.append({"screen": str(name), "error": "different screenshot dimensions"})
            continue
        diff = ImageChops.difference(a, b)
        count = sum(1 for pixel in diff.getdata() if pixel != (0, 0, 0))
        destination = out / name
        destination.parent.mkdir(parents=True, exist_ok=True)
        diff.save(destination)
        rows.append({"screen": str(name), "changed_pixels_percent": round(100 * count / (a.width * a.height), 3)})
report = {"matched": rows, "missing_before": sorted(map(str, new - old)), "missing_after": sorted(map(str, old - new))}
(out / "comparison.json").write_text(json.dumps(report, indent=2))
print(f"Matched {len(rows)} screenshots. Missing before: {len(new-old)}, missing after: {len(old-new)}.")
if not rows or new != old or any("error" in row for row in rows):
    sys.exit(1)
