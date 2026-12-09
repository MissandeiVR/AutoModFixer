import difflib
import json
import re
import sys
from pathlib import Path

MANUAL_FIXES = {}

def main():
    here = Path(__file__).resolve().parent
    scan_path = Path(sys.argv[1]) if len(sys.argv) > 1 else here / "scan.json"
    game_path = Path(sys.argv[2]) if len(sys.argv) > 2 else here / "game_methods.json"
    fixes_path = Path(sys.argv[3]) if len(sys.argv) > 3 else here / "fixes.json"

    if not scan_path.exists() or not game_path.exists():
        return

    scanned_mods = json.loads(scan_path.read_text(encoding="utf-8"))
    game_methods = json.loads(game_path.read_text(encoding="utf-8"))

    active_fixes = dict(MANUAL_FIXES)

    # Auto-detect broken member references by checking ClassName::MethodName against game_methods.json
    ref_pattern = re.compile(r"\s([A-Za-z0-9_.+`]+)::([A-Za-z0-9_]+)\(")

    for mod_name, refs in scanned_mods.items():
        for ref in refs:
            match = ref_pattern.search(ref)
            if not match:
                continue

            class_name, method_name = match.group(1), match.group(2)
            if class_name in game_methods:
                valid_methods = game_methods[class_name]
                if method_name not in valid_methods and method_name not in active_fixes:
                    # Fuzzy match closest renamed method on the same class
                    candidates = difflib.get_close_matches(method_name, valid_methods, n=1, cutoff=0.6)
                    if candidates:
                        active_fixes[method_name] = candidates[0]

    fixes_path.write_text(json.dumps(active_fixes, indent=2), encoding="utf-8")
    print(f"Saved {len(active_fixes)} fix rule(s) to {fixes_path}")

if __name__ == "__main__":
    main()
