#!/usr/bin/env python3
"""Zero-dependency validator for the Open DAX Conformance Suite (conformance/v1)."""

import glob
import json
import os
import re
import sys

VALID_SOURCE_KINDS = {
    "Expression",
    "Query",
    "UdfBody",
    "VisualCalculation",
    "FormulaDefinition",
}
VALID_RENAME_KINDS = {"LocalSymbol", "Table", "QualifiedObject", "UnqualifiedReference"}
ID_PATTERN = re.compile(r"^DAX-[0-9]{2}-[0-9]{3}$")


def main() -> int:
    root = os.path.dirname(os.path.abspath(__file__))
    files = sorted(glob.glob(os.path.join(root, "v1", "*.json")))
    if not files:
        sys.stderr.write("conformance: FAIL - no fixture files found in conformance/v1/\n")
        return 1

    seen_ids: set[str] = set()
    total = 0
    valid_count = 0
    invalid_count = 0
    categories: dict[str, int] = {}

    for path in files:
        rel = os.path.relpath(path, root)
        try:
            data = json.load(open(path, "r", encoding="utf-8"))
        except Exception as exc:
            sys.stderr.write(f"conformance: FAIL - invalid JSON in {rel}: {exc}\n")
            return 1

        if data.get("suiteVersion") != "1.0":
            sys.stderr.write(f"conformance: FAIL - {rel} suiteVersion must be '1.0'\n")
            return 1

        category = data.get("category")
        if not isinstance(category, str) or not category.strip():
            sys.stderr.write(f"conformance: FAIL - {rel} missing category\n")
            return 1

        cases = data.get("cases")
        if not isinstance(cases, list) or not cases:
            sys.stderr.write(f"conformance: FAIL - {rel} must contain at least one case\n")
            return 1

        categories[category] = len(cases)
        for idx, case in enumerate(cases):
            cid = case.get("id")
            if not isinstance(cid, str) or not ID_PATTERN.match(cid):
                sys.stderr.write(f"conformance: FAIL - {rel}[{idx}] invalid id: {cid!r}\n")
                return 1
            if cid in seen_ids:
                sys.stderr.write(f"conformance: FAIL - duplicate fixture id: {cid}\n")
                return 1
            seen_ids.add(cid)

            sk = case.get("sourceKind")
            if sk not in VALID_SOURCE_KINDS:
                sys.stderr.write(f"conformance: FAIL - {cid} invalid sourceKind: {sk!r}\n")
                return 1

            src = case.get("source")
            if not isinstance(src, str):
                sys.stderr.write(f"conformance: FAIL - {cid} source must be a string\n")
                return 1

            exp_valid = case.get("expectedValid")
            if not isinstance(exp_valid, bool):
                sys.stderr.write(f"conformance: FAIL - {cid} expectedValid must be a boolean\n")
                return 1

            diag_codes = case.get("expectedDiagnosticCodes")
            if diag_codes is not None:
                if not isinstance(diag_codes, list) or not all(isinstance(c, str) for c in diag_codes):
                    sys.stderr.write(f"conformance: FAIL - {cid} expectedDiagnosticCodes must be string[]\n")
                    return 1
                if exp_valid and len(diag_codes) > 0:
                    sys.stderr.write(f"conformance: FAIL - {cid} cannot be expectedValid=true with expectedDiagnosticCodes\n")
                    return 1

            rename = case.get("renameCheck")
            if rename is not None:
                if rename.get("kind") not in VALID_RENAME_KINDS:
                    sys.stderr.write(f"conformance: FAIL - {cid} invalid renameCheck.kind\n")
                    return 1
                if not isinstance(rename.get("expectedUpdatedText"), str):
                    sys.stderr.write(f"conformance: FAIL - {cid} renameCheck missing expectedUpdatedText\n")
                    return 1

            total += 1
            if exp_valid:
                valid_count += 1
            else:
                invalid_count += 1

    print(
        json.dumps(
            {
                "status": "pass",
                "suiteVersion": "1.0",
                "files": len(files),
                "totalCases": total,
                "validCases": valid_count,
                "negativeCases": invalid_count,
                "categories": categories,
            }
        )
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
