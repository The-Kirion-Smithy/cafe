#!/usr/bin/env python3
"""
PRINT-R1 PDF Binary & Visual Verifier.
Inspects actual Chromium-generated BEFORE & AFTER PDFs using poppler-utils (`pdfinfo`, `pdftotext`, `pdftoppm`):
- Verifies exact page count (1 continuous roll page per thermal receipt, zero blank page 2)
- Verifies exact nominal thermal roll width (58mm +/- 1.5mm or 80mm +/- 1.5mm, never A4/Letter)
- Extracts PDF text and asserts authoritative transaction fields, totals, discounts, reprints,
  non-fiscal notices, and ZERO application chrome / browser headers-footers
- Rasterizes every page of every BEFORE & AFTER PDF into PNG previews for human TA inspection
"""
import json
import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

PTS_PER_MM = 72.0 / 25.4

FORBIDDEN_CHROME = [
    "Counter sell & tender",
    "Search menu",
    "Blind count confidentiality",
    "Qualification workspace",
    "Refresh data",
    "Sign out",
    "System diagnostics",
    "https://localhost",
    "http://localhost",
]

AFTER_SPECS = [
    ("after-normal-sale-80mm.pdf", 80.0, ["INTERNAL OPERATIONAL RECEIPT", "ORIGINAL", "RCP-000001", "Synthetic coffee", "₱100.00", "₱150.00", "₱50.00", "CHANGE", "NON-VAT"], []),
    ("after-normal-sale-58mm.pdf", 58.0, ["INTERNAL OPERATIONAL RECEIPT", "ORIGINAL", "RCP-000001", "Synthetic coffee", "₱100.00", "₱150.00", "₱50.00", "CHANGE", "NON-VAT"], []),
    ("after-ctrlp-live-app-80mm.pdf", 80.0, ["INTERNAL OPERATIONAL RECEIPT", "ORIGINAL", "RCP-000001", "Synthetic coffee", "₱100.00", "NON-VAT"], []),
    ("after-kitchen-ticket-80mm.pdf", 80.0, ["KITCHEN PREPARATION TICKET", "Synthetic coffee", "KITCHEN COPY", "PRICES CONCEALED"], ["₱", "TOTAL", "CHANGE"]),
    ("after-multi-item-long-names-80mm.pdf", 80.0, ["INTERNAL OPERATIONAL RECEIPT", "ORIGINAL", "Matcha", "Croissant", "Synthetic coffee", "₱370.00", "₱110.00", "₱100.00", "₱580.00", "₱600.00", "₱20.00", "NON-VAT"], []),
    ("after-multi-item-long-names-58mm.pdf", 58.0, ["INTERNAL OPERATIONAL RECEIPT", "ORIGINAL", "Matcha", "Croissant", "Synthetic coffee", "₱370.00", "₱110.00", "₱100.00", "₱580.00", "₱600.00", "₱20.00", "NON-VAT"], []),
    ("after-discounted-sale-80mm.pdf", 80.0, ["INTERNAL OPERATIONAL RECEIPT", "ORIGINAL", "SUBTOTAL", "₱285.00", "PROMO10", "-₱28.50", "₱256.50", "NON-VAT"], []),
    ("after-discounted-sale-58mm.pdf", 58.0, ["INTERNAL OPERATIONAL RECEIPT", "ORIGINAL", "SUBTOTAL", "₱285.00", "PROMO10", "-₱28.50", "₱256.50", "NON-VAT"], []),
    ("after-authorized-reprint-80mm.pdf", 80.0, ["INTERNAL OPERATIONAL RECEIPT", "REPRINT", "Matcha", "₱580.00", "NON-VAT"], []),
    ("after-authorized-reprint-58mm.pdf", 58.0, ["INTERNAL OPERATIONAL RECEIPT", "REPRINT", "Matcha", "₱580.00", "NON-VAT"], []),
]


def inspect_pdf(pdf_path: Path, png_dir: Path):
    info_out = subprocess.check_output(["pdfinfo", str(pdf_path)], text=True, stderr=subprocess.STDOUT)
    pages_m = re.search(r"Pages:\s+(\d+)", info_out)
    size_m = re.search(r"Page size:\s+([\d.]+)\s+x\s+([\d.]+)\s+pts", info_out)
    pages = int(pages_m.group(1)) if pages_m else 0
    width_mm = round(float(size_m.group(1)) / PTS_PER_MM, 2) if size_m else 0.0
    height_mm = round(float(size_m.group(2)) / PTS_PER_MM, 2) if size_m else 0.0

    text = subprocess.check_output(["pdftotext", "-layout", str(pdf_path), "-"], text=True, stderr=subprocess.STDOUT)
    png_dir.mkdir(parents=True, exist_ok=True)
    prefix = png_dir / pdf_path.stem
    subprocess.check_call(["pdftoppm", "-png", "-r", "180", str(pdf_path), str(prefix)])
    pngs = sorted(p.name for p in png_dir.glob(f"{pdf_path.stem}-*.png"))
    return {
        "file": pdf_path.name,
        "bytes": pdf_path.stat().st_size,
        "pages": pages,
        "width_mm": width_mm,
        "height_mm": height_mm,
        "pngs": pngs,
        "text": text,
    }


def main():
    if len(sys.argv) < 2:
        raise SystemExit("Usage: verify-receipt-pdfs.py <evidence-dir>")
    root = Path(sys.argv[1]).resolve()
    for tool in ("pdfinfo", "pdftotext", "pdftoppm"):
        if not shutil.which(tool):
            raise SystemExit(f"Required poppler-utils binary missing: {tool}")

    report = {"before": None, "after": [], "failures": []}

    before_pdf = root / "before" / "before-receipt-80mm-87d5fde.pdf"
    if before_pdf.exists():
        b_info = inspect_pdf(before_pdf, root / "rendered-previews" / "before")
        b_has_chrome = any(tok in b_info["text"] for tok in FORBIDDEN_CHROME)
        b_is_full_sheet = b_info["width_mm"] > 150.0
        report["before"] = {
            **{k: v for k, v in b_info.items() if k != "text"},
            "defect_confirmed_app_chrome_present": b_has_chrome,
            "defect_confirmed_non_thermal_sheet": b_is_full_sheet,
            "extracted_text_excerpt": b_info["text"][:500],
        }
        if not (b_has_chrome or b_is_full_sheet):
            report["failures"].append("BEFORE baseline PDF did not reproduce the expected full-page app-chrome defect")

    for filename, expected_w_mm, required, extra_forbidden in AFTER_SPECS:
        pdf_path = root / "after" / filename
        if not pdf_path.exists():
            report["failures"].append(f"Missing expected AFTER PDF: {filename}")
            continue
        info = inspect_pdf(pdf_path, root / "rendered-previews" / "after")
        entry = {
            **{k: v for k, v in info.items() if k != "text"},
            "expected_width_mm": expected_w_mm,
            "checks": [],
        }
        if info["pages"] != 1:
            report["failures"].append(f"{filename}: expected 1 page, got {info['pages']}")
        if abs(info["width_mm"] - expected_w_mm) > 1.5:
            report["failures"].append(f"{filename}: expected width ~{expected_w_mm}mm, got {info['width_mm']}mm")
        if info["height_mm"] < 40.0 or info["height_mm"] > 400.0:
            report["failures"].append(f"{filename}: unexpected thermal roll height {info['height_mm']}mm")
        collapsed_text = re.sub(r"\s+", " ", info["text"])
        for req in required:
            if req not in collapsed_text:
                report["failures"].append(f"{filename}: missing expected text '{req}'")
        for bad in FORBIDDEN_CHROME + extra_forbidden:
            if bad in collapsed_text:
                report["failures"].append(f"{filename}: forbidden text leaked into PDF: '{bad}'")
        entry["text_preview"] = info["text"].strip()
        report["after"].append(entry)

    out_json = root / "pdf-verification-report.json"
    out_json.write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8")
    print(f"Verified {len(report['after'])} AFTER PDFs; failures={len(report['failures'])}")
    for r in report["after"]:
        print(f"  OK {r['file']}: {r['pages']}p {r['width_mm']}mm x {r['height_mm']}mm ({r['bytes']}B) pngs={r['pngs']}")
    if report["before"]:
        b = report["before"]
        print(f"  BEFORE {b['file']}: {b['pages']}p {b['width_mm']}mm x {b['height_mm']}mm chrome={b['defect_confirmed_app_chrome_present']} non_thermal={b['defect_confirmed_non_thermal_sheet']}")
    if report["failures"]:
        for f in report["failures"]:
            print("FAIL:", f, file=sys.stderr)
        sys.exit(1)


if __name__ == "__main__":
    main()
