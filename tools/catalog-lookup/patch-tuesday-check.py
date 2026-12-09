#!/usr/bin/env python3
###############################################################################################
##  Catalog Lookup — patch-tuesday-check
##
##  Does the Analog catalog include a Microsoft Patch Tuesday? Pulls the month's KBs and CVEs
##  from the public MSRC CVRF API and checks each KB against:
##    * kb_info.json                    — supersedence (kb_tree), build (kb_base), KB→CVE (kb_cves)
##    * patch_system_aggregation_v2.json — release date / download (what the OS patch scan offers)
##  then checks every kb_info section's build table is current, counts how many of the month's
##  CVEs are mapped anywhere, and compares the gaps with the previous month (standing, regression,
##  or no equivalent KB last month). Ends with a summary ready to paste into Teams.
##
##  Usage:
##      python3 patch-tuesday-check.py                    # latest Patch Tuesday on or before today
##      python3 patch-tuesday-check.py --month 2026-Oct   # a specific month
##      python3 patch-tuesday-check.py --json out.json    # also write the full results
##      python3 patch-tuesday-check.py --detail           # every KB, per kb_info section
##
##  Run the SDK downloader first so the catalog is current. Needs network access to
##  api.msrc.microsoft.com (no key).
##
##  Created by Chris Seiler — OPSWAT OEM Field CTO
###############################################################################################

import argparse
import json
import os
import re
import sys
import urllib.request
from collections import Counter, defaultdict
from datetime import date, datetime, timedelta

import _catalog as cat

MSRC = "https://api.msrc.microsoft.com/cvrf/v3.0"
MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"]

# kb_info section -> how it is named in the summary
SECTION_NAMES = {"win10": "Win 10", "win11": "Win 11", "winserver2016": "Server 2016",
                 "winserver2019": "Server 2019", "winserver2022": "Server 2022",
                 "winserver2025": "Server 2025"}
# Windows client build -> version, for labelling cumulatives
BUILD_VERSIONS = {"14393": "1607", "17763": "1809", "19044": "21H2", "19045": "22H2",
                  "22000": "21H2", "22621": "22H2", "22631": "23H2", "26100": "24H2",
                  "26200": "25H2", "26300": "26H2", "28000": "26H1"}

# MSRC product name -> family, for grouping CVEs the catalog does not map (first match wins)
FAMILIES = [
    (r"Mariner|Azure Linux", "Azure Linux / CBL-Mariner"),
    (r"Edge", "Microsoft Edge (Chromium)"),
    (r"SQL Server", "SQL Server"),
    (r"Exchange", "Exchange"),
    (r"Skype", "Skype for Business"),
    (r"Office|Excel|Word|Outlook|PowerPoint|365 Apps|SharePoint|Visio|Access|Publisher|OneNote",
     "Office / SharePoint"),
    (r"^Windows|Windows Server|Raw Image Extension|HEVC|AV1|Extension", "Windows"),
    (r"Azure|azure-", "Azure services"),
]

# KB product name -> group, for the gap lines in the Teams summary (first match wins)
GAP_GROUPS = [
    (r"\.NET Framework", ".NET Framework"),
    (r"^\.NET \d", ".NET on Linux"),
    (r"SQL Server", "SQL Server"),
    (r"Exchange", "Exchange Server"),
    (r"Skype", "Skype for Business Server"),
    (r"Windows Server 2012", "Windows Server 2012 / 2012 R2"),
    (r"SharePoint|Office", "Office / SharePoint"),
    (r"Windows", "Windows"),
]

STATE_LABELS = {"covered": "Covered", "nocve": "Patch entry but no CVE mapping",
                "kbinfo_only": "In kb_info but no patch entry", "missing": "Missing"}


# --- months -----------------------------------------------------------------------------------

def second_tuesday(year, month):
    first = date(year, month, 1)
    return first + timedelta(days=(1 - first.weekday()) % 7 + 7)


def latest_patch_tuesday(today=None):
    """The most recent Patch Tuesday on or before today, as 'YYYY-Mon'."""
    today = today or date.today()
    pt = second_tuesday(today.year, today.month)
    if pt > today:
        y, m = (today.year, today.month - 1) if today.month > 1 else (today.year - 1, 12)
        pt = second_tuesday(y, m)
    return f"{pt.year}-{MONTHS[pt.month - 1]}"


def previous_month(month):
    year, mon = month.split("-")
    i = MONTHS.index(mon.capitalize())
    return f"{int(year) - 1}-Dec" if i == 0 else f"{year}-{MONTHS[i - 1]}"


# --- MSRC -------------------------------------------------------------------------------------

def msrc_get(url):
    req = urllib.request.Request(url, headers={"Accept": "application/json"})
    with urllib.request.urlopen(req, timeout=180) as resp:
        return json.load(resp)


def fetch_msrc(month):
    """{release, date, revised, kbs: {kb: {products, cves}}, cves: {cve: {products, has_kb}}}.

    A KB is a Vendor Fix remediation (Type 2) whose description is a bare number.
    """
    upd = msrc_get(f"{MSRC}/updates('{month}')")["value"][0]
    doc = msrc_get(upd["CvrfUrl"])

    products = {}

    def walk(branch):
        for child in branch.get("Branch", []) or []:
            walk(child)
        for p in branch.get("FullProductName", []) or []:
            products[p["ProductID"]] = p["Value"]

    walk(doc.get("ProductTree", {}))

    kbs = defaultdict(lambda: {"products": set(), "cves": set()})
    cves = {}
    for vuln in doc.get("Vulnerability", []):
        cve = vuln.get("CVE")
        prods = {products.get(pid, pid)
                 for st in vuln.get("ProductStatuses", []) or []
                 for pid in st.get("ProductID", []) or []}
        has_kb = False
        for rem in vuln.get("Remediations", []) or []:
            desc = str((rem.get("Description") or {}).get("Value", "")).strip()
            if rem.get("Type") != 2 or not desc.isdigit():
                continue
            has_kb = True
            kbs[desc]["cves"].add(cve)
            kbs[desc]["products"].update(products.get(pid, pid) for pid in rem.get("ProductID", []) or [])
        cves[cve] = {"products": sorted(prods), "has_kb": has_kb}

    return {"release": upd.get("ID"), "date": upd.get("InitialReleaseDate"),
            "revised": upd.get("CurrentReleaseDate"), "cves": cves,
            "kbs": {kb: {"products": sorted(d["products"]), "cves": sorted(d["cves"])}
                    for kb, d in sorted(kbs.items())}}


# --- catalog ----------------------------------------------------------------------------------

def build_key(build):
    return [int(p) if p.isdigit() else 0 for p in build.split(".")]


def date_key(value):
    try:
        return datetime.strptime(value, "%m/%d/%Y")
    except ValueError:
        return datetime.min


class Catalog:
    def __init__(self, server):
        self.server = server
        data = cat.load_json(os.path.join(server, "kb_info.json"))
        self.header, self.sections = {}, {}
        for element in data.get("oesis", []):
            for key, value in element.items():
                if key == "header":
                    self.header = value
                elif key != "id_os_map" and isinstance(value, dict):
                    self.sections[key] = value

        self.kb_cves = defaultdict(set)         # kb -> {CVE-...} across all sections
        self.superseded_by = defaultdict(set)   # (section, kb) -> {newer kbs}
        for label, sec in self.sections.items():
            for kb, rec in (sec.get("kb_tree") or {}).items():
                for old in rec.get("supersede_kbs") or []:
                    self.superseded_by[(label, str(old))].add(str(kb))
            for kb, entry in (sec.get("kb_cves") or {}).items():
                raw = entry.get("cves", []) if isinstance(entry, dict) else (entry or [])
                self.kb_cves[str(kb)].update(
                    c for c in (cat.normalize_numeric_cve(x) for x in raw) if c)
        self.os_cves = set().union(*self.kb_cves.values()) if self.kb_cves else set()

        self.patches = {}   # kb -> {dates, title}
        for rec in cat.read_records(os.path.join(server, "patch_system_aggregation_v2.json")):
            entry = self.patches.setdefault(str(rec.get("kb_id")), {"dates": set(), "title": None})
            for pkg in rec.get("packages") or []:
                if pkg.get("release_date"):
                    entry["dates"].add(str(pkg["release_date"]))
                entry["title"] = entry["title"] or pkg.get("title")

        self.in_cves_json = self._cve_ids("cves.json")
        self.in_third_party = self._cve_ids("vuln_associations.json")

    def _cve_ids(self, name):
        path = os.path.join(self.server, name)
        if not os.path.isfile(path):
            return set()
        with open(path, "r", encoding="utf-8") as f:
            return set(re.findall(r"CVE-\d{4}-\d{4,}", f.read()))

    def kb_info_hits(self, kb, prev_kbs):
        """Per-section kb_info detail for one KB."""
        hits = []
        for label, sec in self.sections.items():
            tree = (sec.get("kb_tree") or {}).get(kb)
            builds = sorted((b for b, bd in (sec.get("kb_base") or {}).items()
                             if any(str(a.get("kb_id")) == kb for a in (bd or {}).get("kb_articles", []))),
                            key=build_key)
            cves = (sec.get("kb_cves") or {}).get(kb)
            if tree is None and not builds and cves is None:
                continue
            raw = cves.get("cves", []) if isinstance(cves, dict) else (cves or [])
            supersedes = {str(x) for x in (tree or {}).get("supersede_kbs") or []}
            hits.append({
                "section": label,
                "cumulative": bool((tree or {}).get("cumulative")),
                "replaces": sorted(supersedes & prev_kbs),
                "builds": builds,
                "cves": len(raw),
                "superseded_by": sorted(self.superseded_by.get((label, kb), set()) - {kb}),
            })
        return hits

    def build_tables(self):
        """Newest build per build line in every section, and which sections share a kb_base."""
        tables, fingerprints = [], defaultdict(list)
        for label, sec in self.sections.items():
            base = sec.get("kb_base") or {}
            lines = {}
            for b in base:
                parts = b.split(".")
                line = ".".join(parts[:3]) if b.startswith("16.") else parts[0]
                if line not in lines or build_key(b) > build_key(lines[line]):
                    lines[line] = b
            newest = {line: (b, [str(a.get("kb_id")) for a in base[b].get("kb_articles", [])])
                      for line, b in lines.items()}
            fingerprints[json.dumps(base, sort_keys=True)].append(label)
            tables.append({"section": label, "builds": len(base), "newest": newest,
                           "_fp": json.dumps(base, sort_keys=True)})
        for t in tables:
            t["shares_with"] = [s for s in fingerprints[t.pop("_fp")] if s != t["section"]]
        return tables


# --- analysis ---------------------------------------------------------------------------------

def family(name):
    for pattern, fam in FAMILIES:
        if re.search(pattern, name):
            return fam
    return "Other"


def analyse(catalog, msrc, prev_kbs):
    rows = []
    for kb, info in msrc["kbs"].items():
        hits = catalog.kb_info_hits(kb, prev_kbs)
        patch = catalog.patches.get(kb)
        state = ("covered" if hits and patch else "nocve" if patch
                 else "kbinfo_only" if hits else "missing")
        rows.append({
            "kb": kb, "products": info["products"], "state": state,
            "msrc_cves": len(info["cves"]),
            "mapped_cves": len(set(info["cves"]) & catalog.kb_cves.get(kb, set())),
            "kb_info": hits,
            "release_dates": sorted(patch["dates"], key=date_key) if patch else [],
        })

    all_cves = set(msrc["cves"])
    mapped = all_cves & (catalog.os_cves | catalog.in_third_party)
    unmapped = all_cves - mapped
    families = Counter()
    for c in unmapped:
        for fam in {family(p) for p in msrc["cves"][c]["products"]} or {"(no product listed)"}:
            families[fam] += 1
    cves = {
        "msrc": len(all_cves),
        "in_cves_json": len(all_cves & catalog.in_cves_json),
        "in_kb_cves": len(all_cves & catalog.os_cves),
        "in_vuln_associations": len(all_cves & catalog.in_third_party),
        "mapped": len(mapped),
        "unmapped": len(unmapped),
        "unmapped_without_kb": sum(not msrc["cves"][c]["has_kb"] for c in unmapped),
        "unmapped_by_family": families.most_common(),
    }
    return rows, cves


def product_key(name):
    """Product name with architecture / CU / build noise removed, to match a KB month to month."""
    name = re.sub(r"\(.*?\)|for (x64|32-bit|arm64)[- ]based systems|cumulative update \d+|\bcu ?\d+",
                  "", name.lower())
    return re.sub(r"\s+", " ", name).strip()


def label_gaps(rows, prev_rows):
    """standing / regression / new state / no equivalent last month, matched on product names."""
    prev_states = defaultdict(set)
    for r in prev_rows:
        for p in r["products"]:
            prev_states[product_key(p)].add(r["state"])
    for r in rows:
        if r["state"] == "covered":
            r["vs_prev"] = None
            continue
        states = set().union(*(prev_states.get(product_key(p), set()) for p in r["products"]))
        if not states:
            r["vs_prev"] = "no equivalent last month"
        elif r["state"] in states:
            r["vs_prev"] = "standing"
        elif "covered" in states:
            r["vs_prev"] = "REGRESSION"
        else:
            r["vs_prev"] = "new (was " + ", ".join(STATE_LABELS[s] for s in sorted(states)) + ")"


def cumulative_label(hits):
    names = []
    for h in hits:
        base = SECTION_NAMES.get(h["section"], h["section"])
        if h["section"] in ("win10", "win11"):
            versions = sorted({BUILD_VERSIONS.get(b.split(".")[0], b.split(".")[0]) for b in h["builds"]})
            base += " " + "/".join(versions) if versions else ""
        names.append(base)
    return " / ".join(names)


def main_cumulatives(rows):
    """This month's OS cumulatives: covered, cumulative, in a Windows section, replacing last month's."""
    out = []
    for r in rows:
        win = [h for h in r["kb_info"] if h["section"] in SECTION_NAMES]
        if (r["state"] == "covered" and win and all(h["cumulative"] for h in win)
                and any(h["replaces"] for h in win) and r["msrc_cves"] > 50):
            out.append(r)
    return sorted(out, key=lambda r: cumulative_label(r["kb_info"]), reverse=True)


def short(products, width=70):
    if not products:
        return ""
    more = f" (+{len(products) - 1})" if len(products) > 1 else ""
    return products[0][:width] + more


# --- report -----------------------------------------------------------------------------------

def gap_groups(rows):
    groups = defaultdict(list)
    for r in rows:
        if r["state"] != "covered":
            groups[r["state"]].append(r)
    return groups


def section_problems(catalog, cumulatives):
    """Build-table issues: shared kb_base, and Windows sections whose newest build is not this
    month's cumulative."""
    problems, tables = [], catalog.build_tables()
    month_kbs = {r["kb"] for r in cumulatives}
    for t in tables:
        if t["section"] not in SECTION_NAMES:
            continue
        if t["shares_with"]:
            problems.append(f"{t['section']} shares its build table with {', '.join(t['shares_with'])}")
        current = [line for line, (_b, kbs) in t["newest"].items() if set(kbs) & month_kbs]
        if not current:
            newest = max(t["newest"].values(), key=lambda v: build_key(v[0]), default=None)
            where = f"newest is {newest[0]} (KB{', KB'.join(newest[1])})" if newest else "no builds"
            problems.append(f"{t['section']} has no build for this month's cumulative; {where}")
    if not any(s.startswith("winserver2012") for s in catalog.sections):
        problems.append("No Server 2012 / 2012 R2 section in kb_info.json")
    return problems, tables


def print_report(catalog, cur, prev, rows, cves, prev_rows, detail):
    c = Counter(r["state"] for r in rows)
    print(f"Patch Tuesday check: {cur['release']} (released {cur['date'][:10]}, MSRC revised "
          f"{(cur['revised'] or '')[:10]}) vs previous month {prev['release']}")
    print(f"Catalog: kb_info.json time {catalog.header.get('time')}  ({catalog.server})")
    print("=" * 78)
    print(f"KBs: {len(rows)}  covered {c['covered']}  patch entry but no CVE {c['nocve']}  "
          f"kb_info only {c['kbinfo_only']}  missing {c['missing']}")

    cumulatives = main_cumulatives(rows)
    print("\nMain Windows cumulatives")
    for r in cumulatives:
        h = r["kb_info"]
        replaces = sorted({k for x in h for k in x["replaces"]})
        builds = sorted({b for x in h for b in x["builds"]}, key=build_key)
        newest = "newest" if not any(x["superseded_by"] for x in h) else \
            "SUPERSEDED by KB" + ", KB".join(sorted({k for x in h for k in x["superseded_by"]}))
        print(f"  {cumulative_label(h):28} KB{r['kb']}  replaces KB{', KB'.join(replaces)}  "
              f"build {', '.join(builds) or 'NONE'}  CVEs {r['mapped_cves']}/{r['msrc_cves']}  {newest}")

    groups = gap_groups(rows)
    for state in ("nocve", "kbinfo_only", "missing"):
        if groups.get(state):
            print(f"\n{STATE_LABELS[state]} ({len(groups[state])})")
            for r in groups[state]:
                dates = f"  released {', '.join(r['release_dates'])}" if r["release_dates"] else ""
                print(f"  KB{r['kb']}  {r['vs_prev']:24} CVEs {r['msrc_cves']:4}  "
                      f"{short(r['products'], 60)}{dates}")

    problems, tables = section_problems(catalog, cumulatives)
    print("\nBuild tables (newest build per line, Windows sections)")
    for t in tables:
        if t["section"] not in SECTION_NAMES:
            continue
        lines = sorted(t["newest"].items(), key=lambda kv: build_key(kv[1][0]))[-4:]
        print(f"  {t['section']:15} " + "   ".join(f"{b} (KB{', KB'.join(k)})" for _l, (b, k) in lines))
    for p in problems:
        print(f"  ! {p}")

    print("\nCVEs")
    for label, cv in ((cur["release"], cves), (prev["release"], None)):
        if cv is None:
            continue
        print(f"  {label}: {cv['mapped']} of {cv['msrc']} mapped (kb_info {cv['in_kb_cves']}, "
              f"third-party {cv['in_vuln_associations']}; {cv['in_cves_json']} in cves.json)")
        print(f"  unmapped {cv['unmapped']}, {cv['unmapped_without_kb']} with no KB: " +
              ", ".join(f"{f} {n}" for f, n in cv["unmapped_by_family"]))

    if detail:
        print("\nEvery KB")
        for r in rows:
            print(f"  {r['state']:11} KB{r['kb']}  CVEs {r['mapped_cves']}/{r['msrc_cves']}  "
                  f"{short(r['products'], 60)}")
            for h in r["kb_info"]:
                print(f"      [{h['section']}] cumulative={'Y' if h['cumulative'] else 'n'} "
                      f"replaces={','.join(h['replaces']) or '-'} builds={','.join(h['builds']) or '-'} "
                      f"cves={h['cves']} "
                      f"{'newest' if not h['superseded_by'] else 'superseded by ' + ','.join(h['superseded_by'])}")
    return cumulatives, problems


def teams_text(catalog, cur, rows, cves, cumulatives, problems):
    groups = gap_groups(rows)
    c = Counter(r["state"] for r in rows)
    out = [f"{cur['release']} Patch Tuesday ({cur['date'][:10]}) vs Analog catalog "
           f"(kb_info.json {str(catalog.header.get('time', ''))[:16]})", ""]

    out.append(f"✅ COVERED: {c['covered']} of {len(rows)} KBs in both kb_info.json and the OS patch data")
    for r in cumulatives:
        builds = sorted({b for h in r["kb_info"] for b in h["builds"]}, key=build_key)
        out.append(f"• {cumulative_label(r['kb_info'])}: KB{r['kb']}, build {', '.join(builds) or 'NONE'}, "
                   f"{r['mapped_cves']}/{r['msrc_cves']} CVEs")
    out.append("")

    def gap_lines(state):
        by_family = defaultdict(list)
        for r in groups.get(state, []):
            name = r["products"][0] if r["products"] else f"KB{r['kb']}"
            fam = next((g for pattern, g in GAP_GROUPS if re.search(pattern, name)), name.split(" for ")[0])
            by_family[fam].append(r)
        lines = []
        for fam, items in sorted(by_family.items(), key=lambda kv: -len(kv[1])):
            labels = Counter(r["vs_prev"] for r in items)
            kbs = ", ".join("KB" + r["kb"] for r in items[:4]) + (" …" if len(items) > 4 else "")
            n_cves = sum(r["msrc_cves"] for r in items)
            lines.append(f"• {fam}: {len(items)} KB{'s' if len(items) > 1 else ''}, {n_cves:,} CVE fixes "
                         f"({kbs}): " + ", ".join(f"{n} {lab}" for lab, n in labels.most_common()))
        return lines

    for state, icon in (("nocve", "⚠️"), ("kbinfo_only", "⚠️"), ("missing", "❌")):
        if groups.get(state):
            out.append(f"{icon} {STATE_LABELS[state].upper()} ({len(groups[state])} KBs)")
            out.extend(gap_lines(state))
            out.append("")

    regressions = [r for r in rows if r.get("vs_prev") == "REGRESSION"]
    out.append("Regressions vs last month: " + (", ".join("KB" + r["kb"] for r in regressions) or "none"))
    if problems:
        out.append("")
        out.append("❌ BUILD TABLE / SECTION PROBLEMS")
        out.extend(f"• {p}" for p in problems)
    else:
        out.append("✅ Every Windows section's build table includes this month's cumulative")
    out.append("")
    fams = ", ".join(f"{f} {n}" for f, n in cves["unmapped_by_family"][:6])
    out.append(f"CVEs: {cves['mapped']:,} of {cves['msrc']:,} mapped. Of the {cves['unmapped']:,} "
               f"unmapped, {cves['unmapped_without_kb']:,} have no KB. By product: {fams}.")
    return "\n".join(out)


def main():
    parser = argparse.ArgumentParser(description="Check a Microsoft Patch Tuesday against the Analog catalog.")
    parser.add_argument("--month", help="Patch Tuesday month as YYYY-Mon, e.g. 2026-Oct "
                                        "(default: the latest one on or before today)")
    parser.add_argument("--json", metavar="PATH", help="also write the full results as JSON")
    parser.add_argument("--detail", action="store_true", help="list every KB with its kb_info sections")
    parser.add_argument("--no-teams", action="store_true", help="skip the paste-into-Teams summary")
    args = parser.parse_args()

    month = args.month or latest_patch_tuesday()
    if not re.fullmatch(r"\d{4}-[A-Za-z]{3}", month):
        parser.error("--month must look like 2026-Oct")
    month = month[:5] + month[5:].capitalize()
    prev_month = previous_month(month)

    server = cat.require_server_dir()
    print(f"Fetching MSRC {month} and {prev_month} ...", file=sys.stderr)
    try:
        cur, prev = fetch_msrc(month), fetch_msrc(prev_month)
    except Exception as exc:   # offline, or a month MSRC has not published
        print(f"ERROR: could not read the MSRC CVRF API: {exc}")
        sys.exit(2)
    print("Reading the catalog (cves.json and vuln_associations.json are large) ...", file=sys.stderr)
    catalog = Catalog(server)

    rows, cves = analyse(catalog, cur, set(prev["kbs"]))
    prev_rows, prev_cves = analyse(catalog, prev, set())
    label_gaps(rows, prev_rows)

    cumulatives, problems = print_report(catalog, cur, prev, rows, cves, prev_rows, args.detail)
    teams = teams_text(catalog, cur, rows, cves, cumulatives, problems)
    if not args.no_teams:
        print("\n" + "=" * 78)
        print("Teams summary (copy below)")
        print("=" * 78)
        print(teams)

    if args.json:
        with open(args.json, "w", encoding="utf-8") as f:
            json.dump({"month": cur["release"], "released": cur["date"], "revised": cur["revised"],
                       "previous_month": prev["release"], "kb_info_time": catalog.header.get("time"),
                       "rows": rows, "cves": cves, "previous_cves": prev_cves,
                       "previous_rows": prev_rows, "build_tables": catalog.build_tables(),
                       "problems": problems, "teams": teams}, f, indent=1)
        print(f"\nWrote {args.json}", file=sys.stderr)


if __name__ == "__main__":
    main()
