"""Compare matching viewport screenshots without accepting or updating baselines."""
import json
import sys
from pathlib import Path
from PIL import Image, ImageChops

before, after, out = map(Path, sys.argv[1:])
out.mkdir(parents=True, exist_ok=True)
old = {p.relative_to(before) for p in before.rglob("*.png")}
new = {p.relative_to(after) for p in after.rglob("*.png")}
# Workspace tests are new and intentionally execute only on the PR revision.
# Require every new screenshot explicitly, while preserving exact matching for
# all pre-existing screenshots. Missing legacy evidence still fails CI.
workspace_evidence = {
    Path(theme) / size / (name + ".png")
    for theme in ("dark", "light")
    for size in ("1920x1080", "1366x768", "1024x768", "390x844")
    for name in ("workspace-empty", "workspace-attachment", "workspace-inspectors", "workspace-restored")
}
missing_workspace = workspace_evidence - new
unexpected_before = workspace_evidence & old
offline_evidence = {
    Path("offline") / (name + ".png")
    for name in ("settings-offline", "mcp-offline", "llm-empty", "settings-no-llm")
}
missing_offline = offline_evidence - new
unexpected_offline_before = offline_evidence & old
# New chat-tree screenshots are deliberately captured only on the PR revision.
chat_tree_evidence = {
    Path(theme) / "1280x800" / (name + ".png")
    for theme in ("dark", "light")
    for name in ("compact-chat-context-menu", "compact-chat-tree")
}
missing_chat_tree = chat_tree_evidence - new
unexpected_chat_tree_before = chat_tree_evidence & old
missing_before = (new - old) - workspace_evidence - offline_evidence - chat_tree_evidence
missing_after = old - new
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
report = {
    "matched": rows,
    "chat_tree_after_only": sorted(map(str, chat_tree_evidence & new)),
    "missing_chat_tree": sorted(map(str, missing_chat_tree)),
    "unexpected_chat_tree_before": sorted(map(str, unexpected_chat_tree_before)),
    "missing_before": sorted(map(str, missing_before)),
    "missing_after": sorted(map(str, missing_after)),
    "workspace_after_only": sorted(map(str, workspace_evidence & new)),
    "missing_workspace": sorted(map(str, missing_workspace)),
    "offline_after_only": sorted(map(str, offline_evidence & new)),
    "missing_offline": sorted(map(str, missing_offline)),
    "unexpected_offline_before": sorted(map(str, unexpected_offline_before)),
    "unexpected_workspace_before": sorted(map(str, unexpected_before)),
}
(out / "comparison.json").write_text(json.dumps(report, indent=2))
print(f"Matched {len(rows)} screenshots. Missing before: {len(missing_before)}, missing after: {len(missing_after)}.")
print(f"New workspace screenshots: {len(workspace_evidence & new)}/{len(workspace_evidence)}.")
if (not rows or missing_before or missing_after or missing_workspace or unexpected_before
        or missing_offline or unexpected_offline_before or missing_chat_tree or unexpected_chat_tree_before or any("error" in row for row in rows)):
    sys.exit(1)
