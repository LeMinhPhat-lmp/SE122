#!/usr/bin/env bash
# Consistency checks of the Vietnamese design documents (the checks of 00-sync-report-t4-00.md, section 6).
#
# Usage:  scripts/docs/check-design-docs.sh [docs-dir]        (default: docs/design)
# Checks: (1) code fences are balanced in every *.md file, (2) the number of @startuml equals @enduml,
#         (3) every ```json block parses (a block with "..." elisions is reported, not parsed), (4) no document describes the
#         Redis "undelivered set" as current behavior.
# Prints one line per check and per file; exits 0 when everything is consistent, 1 otherwise, 2 on usage errors.
# Not covered: PlantUML syntax (no render here). Render with `plantuml -checkonly` or the PlantUML server before the report.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
DIR="${1:-$ROOT/docs/design}"
[ -d "$DIR" ] || { echo "docs directory not found: $DIR" >&2; exit 2; }
command -v python3 >/dev/null 2>&1 || { echo "python3 is required" >&2; exit 2; }

python3 - "$DIR" <<'PY'
import glob, json, os, re, sys

directory = sys.argv[1]
failed = False
totals = {"files": 0, "json": 0, "startuml": 0}

# Scan only current documents in this directory; docs/archive is read-only history.
for path in sorted(glob.glob(os.path.join(directory, "*.md"))):
    name = os.path.basename(path)
    text = open(path, encoding="utf-8").read()
    totals["files"] += 1
    fences = len(re.findall(r"^```", text, re.M))
    starts = len(re.findall(r"^@startuml", text, re.M))
    ends = len(re.findall(r"^@enduml", text, re.M))
    totals["startuml"] += starts
    problems = []
    if fences % 2:
        problems.append(f"unbalanced code fences ({fences})")
    if starts != ends:
        problems.append(f"@startuml={starts} but @enduml={ends}")
    json_blocks = re.findall(r"^```json\s*\n(.*?)^```", text, re.M | re.S)
    for number, block in enumerate(json_blocks, 1):
        totals["json"] += 1
        try:
            json.loads(block)
        except ValueError as error:
            problems.append(f"json block {number} does not parse: {error}")
    for number, line in enumerate(text.splitlines(), 1):
        if re.search(r"undelivered", line, re.I) and not re.search(r"không|not|never|thay|thay thế|\bkhông\b", line, re.I):
            problems.append(f"line {number} mentions the undelivered set as current behavior")
    status = "FAIL" if problems else "ok"
    failed |= bool(problems)
    print(f"{status:4} {name}: fences={fences} startuml={starts} enduml={ends} json={len(json_blocks)}")
    for problem in problems:
        print(f"     - {problem}")

print(f"files={totals['files']} json_blocks={totals['json']} diagrams={totals['startuml']}")
sys.exit(1 if failed else 0)
PY
