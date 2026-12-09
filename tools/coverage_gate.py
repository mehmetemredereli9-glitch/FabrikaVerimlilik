"""Kod kapsamı eşiği (CI). Cobertura raporundan uygulama kodunun satır kapsamını hesaplar ve eşiklerin altındaysa
derlemeyi kırar. Migration'lar ve derleyicinin ürettiği kod (Razor görünümleri, kaynak üreticiler) sayılmaz.

Kullanım: python3 tools/coverage_gate.py "TestResults/**/coverage.cobertura.xml"
"""
import glob
import os
import sys
import xml.etree.ElementTree as ET

# Eşikler, ilk ölçümün biraz altında tutulur: kapsam düşerse (test silinir / testsiz kod eklenirse) CI kırılır.
THRESHOLDS = {
    "İş kuralları (Services)": ("FabrikaVerimlilik.Services.", 80.0),
    "Veri katmanı (Data)": ("FabrikaVerimlilik.Data.", 90.0),
    "Uygulama geneli": ("FabrikaVerimlilik.", 70.0),
}
EXCLUDED = ("FabrikaVerimlilik.Migrations.",)


def main(pattern: str) -> int:
    files = glob.glob(pattern, recursive=True)
    if not files:
        print("::error::Kapsam raporu bulunamadı: " + pattern)
        return 1

    lines = {}  # (dosya, satır) -> kapsandı mı; aynı satır birden çok sınıfta görünürse bir kez sayılır
    for path in files:
        for cls in ET.parse(path).getroot().iter("class"):
            name = cls.get("name", "")
            if not name.startswith("FabrikaVerimlilik.") or name.startswith(EXCLUDED):
                continue
            for line in cls.iter("line"):
                key = (cls.get("filename"), line.get("number"), name.split("/")[0].split("<")[0])
                lines[key] = lines.get(key, False) or int(line.get("hits", "0")) > 0

    failed = False
    rows = ["| Kapsam | Satır | Eşik | Sonuç |", "|---|---|---|---|"]
    for label, (prefix, threshold) in THRESHOLDS.items():
        selected = [covered for (f, n, cls), covered in lines.items() if cls.startswith(prefix)]
        pct = 100.0 * sum(selected) / max(1, len(selected))
        ok = pct >= threshold
        failed |= not ok
        rows.append(f"| {label} | %{pct:.1f} ({sum(selected)}/{len(selected)}) | %{threshold:.0f} | {'✅' if ok else '❌'} |")

    report = "### Kod kapsamı eşiği\n\n" + "\n".join(rows) + "\n"
    print(report)
    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary:
        with open(summary, "a", encoding="utf-8") as f:
            f.write(report)
    if failed:
        print("::error::Kod kapsamı eşiğin altında.")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "TestResults/**/coverage.cobertura.xml"))
