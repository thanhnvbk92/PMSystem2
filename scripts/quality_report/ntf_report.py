"""NTF report for NAD FCT (English deck, Haengsung template, page 2 = user's 'NAD FCT NTF RATE' form).

  python ntf_report.py [--groups "Line 6-1=BMW ICON25 NAD" "Line 6-1=BMW Wave High NAD" "Line 6-2=BMW Wave High NAD"]
                       [--action 2026-11-10] [--before-days 28] [--out Reports/...pptx]

NTF = PID-Station pairs that were NG at least once / all PID-Station pairs, cohort = first test of the pair
in the period (pcb_ntf_summaries). A pair that was NG only for a job change (CHANGE_JOB) is not NG.
NTF NG item = NG step of the first NG of the pair (pcb_ntf_summaries.first_ng_error_code / first_ng_channel_id).
Before / after per model and line: the first action date of that line and model in Reports/ImprovementList.xlsx
(--action when the list has none); before = the --before-days days before it, after = from it until today.
"""
import argparse, datetime as dt, json, os, re, sys
from collections import defaultdict
HERE = os.path.dirname(os.path.abspath(__file__)); sys.path.insert(0, HERE)
import qfast, improvements
from pptlib import *
import pca
from pca import pca_page, verification_summary
pca.MODE = "ntf"                                                # everything in this report is NTF (units), not test attempts

ap = argparse.ArgumentParser()
ap.add_argument("--groups", nargs="+", default=["Line 6-1=BMW ICON25 NAD", "Line 6-1=BMW Wave High NAD", "Line 6-2=BMW Wave High NAD"])
ap.add_argument("--action", default="2026-11-10"); ap.add_argument("--before-days", type=int, default=28)
ap.add_argument("--name", default="NAD FCT", help="report name, e.g. 'ICON25 Main FCT'")
ap.add_argument("--trend-start", default=None, help="first month of the monthly trend (YYYY-MM); default: 4 months before the last month")
ap.add_argument("--today", default=None); ap.add_argument("--out", default=None); ap.add_argument("--reports-dir", default=None)
A = ap.parse_args()
TODAY = dt.date.fromisoformat(A.today) if A.today else dt.date.today()
cfg = json.load(open(os.path.join(HERE, "report_config.json"), encoding="utf-8"))
EXCL = set(cfg.get("excluded_error_codes", ["UNKNOWN", "UNKNOWN_DEFECT"]))
NOT_A_TEST = cfg.get("not_a_test_regex") or "^$NONE"
ROOT = os.path.abspath(os.path.join(HERE, "..", ".."))
RD = A.reports_dir or os.path.join(ROOT, "Reports")
NAME = A.name
OUT = A.out or os.path.join(RD, f"{NAME.replace(' ', '_')}_NTF_Report_{TODAY - dt.timedelta(days=1):%Y-%m-%d}.pptx")
GROUPS = sorted((tuple(g.split("=", 1)) for g in A.groups), key=lambda g: (g[1], g[0]))   # (line, model), by model then line
ITEMS = improvements.read_list(os.path.join(RD, "ImprovementList.xlsx"))
ACTS = []                                                      # per group: action start (first action of that line + model)
for l, m in GROUPS:
    ds = sorted(it["date"] for it in ITEMS if it["line"] == l and it["model"] == m)
    ACTS.append(ds[0] if ds else dt.date.fromisoformat(A.action))
NOACT = [not any(it["line"] == l and it["model"] == m for it in ITEMS) for l, m in GROUPS]   # no action yet: --action = period start
# with an action: the --before-days days before it; without one: the whole month before --action (month vs month)
BEF = [(((a - dt.timedelta(days=1)).replace(day=1)) if na else a - dt.timedelta(days=A.before_days), a) for a, na in zip(ACTS, NOACT)]
AFT = [(a, TODAY) for a in ACTS]
TSS = [a - dt.timedelta(weeks=10) - dt.timedelta(days=(a - dt.timedelta(weeks=10)).weekday()) for a in ACTS]   # weekly trend start
_last = (TODAY - dt.timedelta(days=1)).replace(day=1)
_m0 = dt.date.fromisoformat(A.trend_start + "-01") if A.trend_start else (_last - dt.timedelta(days=100)).replace(day=1)
MONTHS = []                                                      # (label, start, end) for the monthly trend
_m = _m0
while _m <= _last:
    _n = (_m + dt.timedelta(days=32)).replace(day=1); MONTHS.append((_m.strftime("%b"), _m, min(_n, TODAY))); _m = _n
W0 = min(TSS + [b[0] for b in BEF] + [_m0])

# ======================= data =======================
conn = qfast.connect(); cur = conn.cursor()
cur.execute("SELECT id, name FROM lines"); LINE_ID = {n: i for i, n in cur.fetchall()}
cur.execute("SELECT id, name FROM models"); MODEL_ID = {n: i for i, n in cur.fetchall()}
cur.execute("SELECT job_file, model_id FROM job_file_model_mappings WHERE model_id IS NOT NULL"); job_model = dict(cur.fetchall())
def eff(job, mid): return job_model.get(job, mid or 0)
LIDS = sorted({LINE_ID[l] for l, _ in GROUPS})
cur.execute("SELECT s.id, s.name, s.line_id FROM stations s WHERE s.line_id = ANY(%s) ORDER BY s.id", (LIDS,))
STN = {}; ST_LINE = {}
for i, n, li in cur.fetchall(): STN[i] = n; ST_LINE[i] = li
SIDS = list(STN)
cur.execute("SELECT id, name, ip_address FROM channels WHERE station_id = ANY(%s)", (SIDS,)); JIG = {i: (n, ip) for i, n, ip in cur.fetchall()}
GKEY = {(LINE_ID[l], MODEL_ID[m]): k for k, (l, m) in enumerate(GROUPS)}

ts_ = lambda d: dt.datetime.combine(d, dt.time())
# cohort: PID-Station pairs whose first test is in the window, with the NG step / jig of their first NG
pairs = {}                                   # (pid, sid) -> (group k, first day)
first_ng = {}                                # (pid, sid) -> (NG step, channel) for pairs that were NG
cur.execute("""SELECT pid, station_id, (first_test_time AT TIME ZONE 'UTC')::date, job_file, model_id, ever_ng,
                      first_ng_error_code, first_ng_channel_id
               FROM pcb_ntf_summaries
               WHERE station_id = ANY(%s) AND pid <> 'None'
                 AND first_test_time >= (%s::timestamp AT TIME ZONE 'UTC') AND first_test_time < (%s::timestamp AT TIME ZONE 'UTC')""",
            (SIDS, ts_(W0), ts_(TODAY)))
for pid, sid, day, job, mid, ng, code, ch in cur.fetchall():
    k = GKEY.get((ST_LINE[sid], eff(job, mid)))
    if k is None: continue
    pairs[(pid, sid)] = (k, day)
    if ng: first_ng[(pid, sid)] = (code or "UNKNOWN_DEFECT", ch)
IMP_ALL = json.loads(json.dumps(improvements.analyze(conn, os.path.join(RD, "ImprovementList.xlsx"), TODAY, sorted(EXCL), NOT_A_TEST), default=str))
MS = (TODAY - dt.timedelta(days=1)).replace(day=1)              # report month
PAIR = next(((m, [k for k, (_, mm) in enumerate(GROUPS) if mm == m]) for m in dict.fromkeys(mm for _, mm in GROUPS)
             if sum(1 for _, mm in GROUPS if mm == m) >= 2), None)
JT = defaultdict(lambda: [0, 0]); JOBS = defaultdict(lambda: defaultdict(int)); HID = defaultdict(lambda: [0, 0])
if PAIR:
    cur.execute("""SELECT s.line_id, s.name, d.channel_id, d.job_file, d.model_id, d.result, sum(d.total_count)::bigint
                   FROM pcb_analytics_daily d JOIN stations s ON s.id = d.station_id
                   WHERE d.bucket_date >= %s AND d.bucket_date < %s AND d.station_id = ANY(%s) AND d.error_code <> 'DEFECT_UNSPECIFIED'
                   GROUP BY 1, 2, 3, 4, 5, 6""", (MS, TODAY, SIDS))
    for li, sn, ch, job, mid, res, n in cur.fetchall():
        if eff(job, mid) != MODEL_ID[PAIR[0]]: continue
        r = JT[(li, sn, ch)]; r[0] += n
        if res in ("NG", "FAIL"): r[1] += n
        JOBS[(li, sn)][job or "?"] += n
conn.close()

def stats(k, a, b, sid=None):
    n = ng = 0; items = defaultdict(int); jigs = defaultdict(lambda: [0, 0]); item_st = defaultdict(lambda: defaultdict(int))
    item_jig = defaultdict(lambda: defaultdict(int))
    for key, (g, d) in pairs.items():
        if g != k or not (a <= d < b) or (sid is not None and key[1] != sid): continue
        n += 1
        f_ = first_ng.get(key)
        if f_:
            ng += 1; code, ch = f_
            jigs[(key[1], ch)][1] += 1
            if code not in EXCL: items[code] += 1; item_st[code][key[1]] += 1; item_jig[code][(key[1], ch)] += 1
        # jig of the pair's test is only known for NG pairs; pair counts per jig use NG pairs only
    return {"pairs": n, "ng": ng, "ntf": ng * 100.0 / n if n else None, "items": items, "item_st": item_st, "item_jig": item_jig, "jigs": jigs}
SB = [stats(k, *BEF[k]) for k in range(len(GROUPS))]; SA = [stats(k, *AFT[k]) for k in range(len(GROUPS))]

# ---- NTF verification of each action: NTF of its NG step at its station, 28 days before vs up to 28 days after ----
import math
from improvements import _in_family
def _p2(nb, tb, na, ta):
    if not tb or not ta: return 1.0
    p_ = (nb + na) / (tb + ta)
    if p_ in (0, 1): return 1.0
    return math.erfc(abs(nb / tb - na / ta) / math.sqrt(p_ * (1 - p_) * (1 / tb + 1 / ta)) / math.sqrt(2))
def ntf_verify(x):
    k = next((i for i, (l, m) in enumerate(GROUPS) if l == x["line"] and m == x["model"]), None)
    if k is None: return x
    sid = next((s_ for s_ in SIDS if STN[s_] == x["station"] and ST_LINE[s_] == LINE_ID[x["line"]]), None)
    d = dt.date.fromisoformat(x["date"][:10]); b0, b1 = d - dt.timedelta(days=28), d
    a0, a1 = d + dt.timedelta(days=1), min(TODAY, d + dt.timedelta(days=29))
    day_u = defaultdict(int); day_f = defaultdict(int); day_s = defaultdict(int); jig_f = defaultdict(int)
    for key, (g, dd_) in pairs.items():
        if g != k or key[1] != sid: continue
        day_u[dd_] += 1
        f_ = first_ng.get(key)
        if f_:
            day_s[dd_] += 1
            if _in_family(f_[0], x["code"]):
                day_f[dd_] += 1
                if a0 <= dd_ < a1: jig_f[f_[1]] += 1
    sm = lambda dct, lo, hi: sum(v for dd_, v in dct.items() if lo <= dd_ < hi)
    ub, ua = sm(day_u, b0, b1), sm(day_u, a0, a1); fb, fa = sm(day_f, b0, b1), sm(day_f, a0, a1)
    rb_ = fb * 100 / ub if ub else None; ra_ = fa * 100 / ua if ua else None
    days_after = max(0, (a1 - a0).days)
    chg = (ra_ - rb_) * 100 / rb_ if rb_ and ra_ is not None else None
    pv = _p2(fb, ub, fa, ua)
    if ua < 300 or days_after < 3 or rb_ is None: verdict = "Insufficient data"
    elif rb_ == 0: verdict = "No baseline"
    elif chg <= -30 and pv < 0.05: verdict = "Effective"
    elif chg <= -10 and pv < 0.05: verdict = "Small improvement"
    elif chg >= 30 and pv < 0.05: verdict = "Worse"
    else: verdict = "No clear effect"
    if days_after < 7 and verdict not in ("Insufficient data", "No baseline"): verdict += " (early)"
    daily = days_after < 14
    pts = []
    if daily:
        for i in range(28 + 1 + days_after):
            dd_ = b0 + dt.timedelta(days=i)
            if dd_ == d or not day_u.get(dd_): continue
            pts.append((dm(dd_), day_f.get(dd_, 0) * 100 / day_u[dd_], dd_ > d, day_u[dd_]))
    else:
        w = b0 - dt.timedelta(days=b0.weekday())
        while w < a1:
            e = w + dt.timedelta(days=7)
            u = sum(v for dd_, v in day_u.items() if w <= dd_ < e and dd_ != d and b0 <= dd_ < a1)
            if u: pts.append((f"W{w.isocalendar()[1]}", sum(v for dd_, v in day_f.items() if w <= dd_ < e and dd_ != d and b0 <= dd_ < a1) * 100 / u, e > a0 + dt.timedelta(days=3), u))
            w = e
    notes = []
    if days_after < 28: notes.append(f"only {days_after} days after")
    tf = sum(jig_f.values())
    if tf >= 10:
        ch_, n_ = max(jig_f.items(), key=lambda kv: kv[1])
        if n_ * 100 >= 40 * tf: notes.append(f"after the action {JIG.get(ch_, (str(ch_), ''))[0]} ({JIG.get(ch_, ('', ''))[1]}) = {n_} of {tf} NG units ({n_ * 100 // tf}%)")
    return dict(x, rate_before=rb_, rate_after=ra_, change_pct=chg, p_value=pv, verdict=verdict, days_after=days_after,
                retest_before=sm(day_s, b0, b1) * 100 / ub if ub else None, retest_after=sm(day_s, a0, a1) * 100 / ua if ua else None,
                trend=pts, trend_daily=daily, notes=notes, before=[b0.isoformat(), b1.isoformat()], after=[a0.isoformat(), a1.isoformat()])
IMP_ALL = [ntf_verify(x) for x in IMP_ALL]                       # same numbers as the monthly report, NTF values for these lines

# ======================= deck =======================
prs = Presentation(os.path.join(HERE, "assets", "skeleton_monthly.pptx")); S = list(prs.slides)
def wk(d): return f"W{d.isocalendar()[1]}"
def PB(k): return f"{dm(BEF[k][0])} to {dm(BEF[k][1] - dt.timedelta(days=1))}"
def PA(k): return f"{dm(AFT[k][0])} to {dm(TODAY - dt.timedelta(days=1))}"
def pc_(v, d=2): return "–" if v is None else f"{v:.{d}f}%"
def short(m): return m.replace("BMW ", "")
def gname(k): return f"{short(GROUPS[k][1])} · {GROUPS[k][0]}"
def jname(sid, ch):
    n, ip = JIG.get(ch, (f"ch {ch}", None)); return f"{STN[sid]} {n}" + (f" ({ip})" if ip else "")

# ---- 1. cover ----
c = S[0]; strip_annotations(c)
set_runs(by_name(c, "Title 1"), [f"{NAME} NTF Report", " · ".join(dict.fromkeys(short(m) for _, m in GROUPS))])
sub = by_name(c, "내용 개체 틀 2")
set_runs(sub, [" · ".join(f"{gname(k)} from {dm(ACTS[k])}" for k in range(len(GROUPS))) + " · PMSystem2 data"]); sub.width = Inches(11)
gt = by_name(c, "Group 46").table
for r in range(len(gt.rows)):
    if gt.cell(r, 0).text_frame.text.strip().startswith("Document"):
        runs = gt.cell(r, 1).text_frame.paragraphs[0].runs; runs[0].text = f"QA-{TODAY:%y%m}-NTF"
        for extra in runs[1:]: extra._r.getparent().remove(extra._r)

# ---- 2. NAD FCT NTF RATE (form) ----
f = Frame(S[2], f"{NAME.upper()} NTF RATE", "NTF = units ever NG / units tested (unit = one PCB at one station) · "
          + ("models with an action: 28 days before vs after it" + (f"; others: {AFT[NOACT.index(True)][0]:%B}" if any(NOACT) else "")
             if not all(NOACT) else f"{AFT[0][0]:%B} (no action in ImprovementList yet)") + " · monthly trend on the next page")
yy = f.section("NTF rate – before vs after" if not any(NOACT) else "NTF rate", y=1.2, unit="(Unit: %)")
cw = 3.92
for k in range(len(GROUPS)):
    x = 0.53 + k * (cw + 0.24); b, a = SB[k], SA[k]
    rect(f.s, x, yy, cw, 1.12, G2, name=f"NTF card {k}")
    textbox(f.s, x + 0.25, yy + 0.08, cw - 0.5, 0.28, [[(short(GROUPS[k][1]), {"size": 14, "bold": True}), (f"  {GROUPS[k][0]}", {"size": 11, "color": G3})]])
    if NOACT[k]:                                                # no action yet: no before / after, the last month only
        textbox(f.s, x + 0.25, yy + 0.32, cw - 0.5, 0.5, [[(pc_(a["ntf"]), {"color": DARK, "size": 26, "bold": True})]])
        textbox(f.s, x + 0.25, yy + 0.8, cw - 0.5, 0.22, [[(f"{AFT[k][0]:%B} · {num(a['pairs'])} units · no action yet", {"color": G3})]], size=10.5)
        continue
    v = (a["ntf"] or 0) - (b["ntf"] or 0); col = GREEN if v < 0 else RED
    textbox(f.s, x + 0.25, yy + 0.32, cw - 0.5, 0.5, [[(pc_(b["ntf"]), {"color": G3, "size": 16}), (" → ", {"color": G3, "size": 16}),
                                                    (pc_(a["ntf"]), {"color": col, "size": 26, "bold": True})]])
    textbox(f.s, x + 0.25, yy + 0.8, cw - 0.5, 0.22, [[(f"{'▼' if v < 0 else '▲'} {abs(v):.2f}%", {"color": col, "bold": True}),
                                                     ("  after vs before", {"color": G3})]], size=10.5)
from improvements import _in_family
from pca import codes_short
def rate(S_, k, fam, sid=None):
    """NTF of an NG step: units whose first NG was in this NG step family / units tested (at this station when given, as on the verification pages)."""
    n = sum(v for c, st_ in S_[k]["item_st"].items() if _in_family(c, fam) for s_, v in st_.items() if sid is None or s_ == sid)
    den = stats(k, *(BEF[k] if S_ is SB else AFT[k]), sid)["pairs"] if sid is not None else S_[k]["pairs"]
    return n * 100.0 / den if den else 0.0
items, acts = [], []            # row i of 'items' and row i of 'acts' are the same finding (one row per action / increased NG step)
for k, (line, model) in enumerate(GROUPS):
    imp = sorted(((n_, x) for n_, x in enumerate(IMP_ALL, 1) if x["line"] == line and x["model"] == model), key=lambda t: (t[1]["date"], t[0]))
    # 1) one row per action of the improvement list: its NG step at its station, and the action done
    for n_, x in imp:
        sid = next((s_ for s_, nm in STN.items() if nm == x["station"] and ST_LINE[s_] == LINE_ID[line]), None)
        items.append((k, STN.get(sid, "–"), codes_short(x["code"]), rate(SB, k, x["code"], sid), rate(SA, k, x["code"], sid), f"Improved #{n_}"))
        acts.append((short(model), line, f"#{n_} {x['action'] or '–'}", f"Done {dm(x['date'])}"))
    # 2) the NG step that increased most and has no action yet, and the action proposed for it
    fams = [x["code"] for _, x in imp]
    cand = []
    for c in set(SA[k]["items"]) | set(SB[k]["items"]):
        if any(_in_family(c, f_) for f_ in fams): continue
        ra_ = SA[k]["items"].get(c, 0) * 100.0 / max(SA[k]["pairs"], 1); rb_ = SB[k]["items"].get(c, 0) * 100.0 / max(SB[k]["pairs"], 1)
        if ra_ > rb_: cand.append((ra_ - rb_, c, rb_, ra_))
    for d_, c, rb_, ra_ in sorted(cand, reverse=True)[:1]:
        stn = max(SA[k]["item_st"][c].items(), key=lambda kv: kv[1])[0]
        items.append((k, STN[stn], c, rb_, ra_, "Increased"))
        n = SA[k]["items"][c]
        jj = sorted(SA[k]["item_jig"][c].items(), key=lambda kv: -kv[1]); top_j = jj[0] if jj else None
        if top_j and top_j[1] * 100 >= 40 * n:
            act = f"Check / clean pins of {jname(*top_j[0])}: {top_j[1] * 100 // n}% of the NG"; cyc = "daily"
        else:
            act = f"{STN[stn]}: analyse NG logs, check limits and fixture"; cyc = "weekly"
        acts.append((short(model), line, act, f"Open ({cyc})"))
assert len(items) == len(acts)
# ---- below the cards: left = what was done on each line and which NG step it improved, right = general periodic actions ----
TY2 = yy + 1.32
y2 = f.section("Key points – top NG steps" if all(NOACT) else ("Key points – actions done / top NG steps" if any(NOACT) else "Key points – actions done and NG steps improved"), y=TY2, w=6.2)
f.section("Actions to keep NTF low", x=6.93, y=TY2, w=5.84, unit="(PIC = role)")
H_ = 6.8 - y2
def short_step(c):                                               # "[34465A] READ_CURRENT(mA)" -> "READ_CURRENT(mA)"
    return re.sub(r"^\[[^\]]+\]\s*", "", codes_short(c))
def short_act(t):                                                # "Replace pin at USB signal location" -> "Replace pin at USB"
    t = re.split(r" which |,", t or "–")[0]
    return re.sub(r"( signal)? location$", "", t.strip())
KP = []                                                          # (level, runs): 0 = model + line, 1 = NG step, 2 = detail
for k, (line, model) in enumerate(GROUPS):
    KP.append((0, [(f"{short(model)} · {line}   ", {"bold": True}),
                   (f"NTF {AFT[k][0]:%b} {SA[k]['ntf']:.2f}%", {"bold": True, "color": DARK}) if NOACT[k] else
                   (f"NTF {SB[k]['ntf']:.2f}% → {SA[k]['ntf']:.2f}%", {"bold": True, "color": GREEN if SA[k]['ntf'] < SB[k]['ntf'] else RED})]))
    done = {}                                                   # (station, NG step) -> actions, rates
    imp = sorted(((n_, x) for n_, x in enumerate(IMP_ALL, 1) if x["line"] == line and x["model"] == model), key=lambda t: (t[1]["date"], t[0]))
    for n_, x in imp:
        sid = next((s_ for s_, nm in STN.items() if nm == x["station"] and ST_LINE[s_] == LINE_ID[line]), None)
        d = done.setdefault((x["station"], x["code"]), {"acts": [], "rb": rate(SB, k, x["code"], sid), "ra": rate(SA, k, x["code"], sid)})
        d["acts"].append(f"#{n_} {short_act(x['action'])}")
    for (stn, code), d in done.items():
        KP.append((1, [(f"{short_step(code)} ({stn})  ", {"bold": True}),
                       (f"{d['rb']:.2f}% → {d['ra']:.2f}%", {"bold": True, "color": GREEN if d["ra"] < d["rb"] else RED})]))
        KP.append((2, [(" · ".join(d["acts"]), {"color": G3})]))
    if not imp:                                                 # no action yet: the NG steps to work on
        for c, n in sorted(SA[k]["items"].items(), key=lambda kv: -kv[1])[:3]:
            sid_c = max(SA[k]["item_st"][c].items(), key=lambda kv: kv[1])[0]
            jj = sorted(SA[k]["item_jig"][c].items(), key=lambda kv: -kv[1])
            jtxt = f" · {jname(*jj[0][0]).split(' (')[0].replace(STN[sid_c] + ' ', '')} {jj[0][1] * 100 // n}%" if jj and jj[0][1] * 100 >= 40 * n else ""
            KP.append((1, [(f"{short_step(c)} ({STN[sid_c]})  ", {"bold": True}), (f"{rate(SA, k, c, sid_c):.2f}%", {"bold": True, "color": DARK}),
                           (jtxt, {"color": G3})]))
kpbox = textbox(f.s, 0.53, y2 + 0.02, 6.2, H_, [r for _, r in KP], size=10, name="Key points")
IND = {0: (0.0, 0.0), 1: (0.28, 0.14), 2: (0.42, 0.0)}           # left margin, hanging indent (inches)
for i_, ((lvl, _), para) in enumerate(zip(KP, kpbox.text_frame.paragraphs)):
    pPr = para._p.get_or_add_pPr()
    mar, hang = IND[lvl]
    pPr.set("marL", str(int(Inches(mar)))); pPr.set("indent", str(-int(Inches(hang))))
    para.space_before = Pt(6 if lvl == 0 and i_ else 1)
    for tag in ("a:buFont", "a:buNone", "a:buChar"):             # bullets come after the spacing in the schema
        for el in pPr.findall(qn(tag)): pPr.remove(el)
    if lvl == 1:                                                 # real PowerPoint bullet on the hanging indent
        etree.SubElement(pPr, qn("a:buFont")).set("typeface", "Arial")
        etree.SubElement(pPr, qn("a:buChar")).set("char", "•")
    else:
        etree.SubElement(pPr, qn("a:buNone"))
# general actions, derived from the kinds of action that worked
acts_txt = " ".join((x["action"] or "").lower() for x in IMP_ALL if (x["line"], x["model"]) in GROUPS and x["verdict"].startswith("Effective"))
pins = [w for w, key in (("power / Phone_ON", "power supply"), ("USB", "usb"), ("MIMO RF", "mimo")) if key in acts_txt]
GEN = []
if "pin" in acts_txt:
    GEN.append((f"Replace pogo pins ({', '.join(pins) or 'all contact points'}) on FID / RF jigs", "Monthly", "Maintenance"))
if "pad" in acts_txt:
    GEN.append(("Clean solder pads where the pins touch the jig board", "Weekly", "Maintenance"))
if "power supply" in acts_txt and ("4v" in acts_txt or "14v" in acts_txt):
    GEN.append(("Check the jig power supply setting (14 V) after a model change", "Each model change", "Production"))
GEN += [
    ("Golden sample (1 OK + 1 NG) on every jig", "Every shift", "Production"),
    ("Jig alarm: one jig with ≥ 40% of the NTF NG units of its station → stop and check", "Daily", "QA"),
    ("Review NTF by jig; verify new actions after 1 and 4 weeks", "Weekly", "QA (team leader)"),
    ("Keep spare pogo pins and one spare jig per station", "Monthly stock check", "Maintenance"),
]
arows = [["#", "Action", "Cycle", "PIC"]] + [[str(i), a_, c_, p_] for i, (a_, c_, p_) in enumerate(GEN, 1)]
table(f.s, 6.93, y2, 5.84, arows, [0.35, 3.29, 1.1, 1.1], row_h=min(0.5, (H_ - 0.34) / len(GEN)), header_h=0.34, size=10,
      cell_fmt=lambda i, j, v: {"align": PP_ALIGN.LEFT} if j == 1 else None, name="NTF actions")
for sh in f.s.shapes:                                           # nothing below 10 pt on this page
    tfs = [sh.text_frame] if sh.has_text_frame else []
    if getattr(sh, "has_table", False) and sh.has_table: tfs = [c.text_frame for r in sh.table.rows for c in r.cells]
    for tf in tfs:
        for pp in tf.paragraphs:
            for r in pp.runs:
                if r.font.size is not None and 4 < r.font.size.pt < 10: r.font.size = Pt(10)

# ---- 3.. detail per model and line ----
DETAIL = [S[3], S[4], S[6], S[7], S[8], S[9]]
for k, sl in enumerate(DETAIL[:len(GROUPS)]):
    line, model = GROUPS[k]
    ACT = ACTS[k]
    f = Frame(sl, f"NTF Detail – {short(model)} · {line}", (f"{model} on {line} · {AFT[k][0]:%B} · no action in ImprovementList yet" if NOACT[k] else
              f"{model} on {line} · before {PB(k)} vs after {PA(k)} (action {dm(ACT)}, {wk(ACT)})"))
    weeks = []; w = TSS[k]
    while w < TODAY:
        e = min(w + dt.timedelta(days=7), TODAY); st_ = stats(k, w, e)
        if st_["pairs"]: weeks.append((w, e, st_))
        w += dt.timedelta(days=7)
    yy = f.section("NTF by week", w=6.0, unit="(Unit: %)")
    if weeks:
        ch = column_chart(f.s, 0.53, yy, 6.0, 2.35, [wk(w_) for w_, _, _ in weeks], [("NTF %", [round(x[2]["ntf"] or 0, 2) for x in weeks])], ["BFBFBF"],
                          fmt='0.0', lo=0, name=f"NTF weekly {k}")
        for i_, (ws, we, _) in enumerate(weeks):
            if we > ACT and not NOACT[k]:
                pt = ch.plots[0].series[0].points[i_]; pt.format.fill.solid(); pt.format.fill.fore_color.rgb = rgb(GREEN)
    textbox(f.s, 0.53, yy + 2.37, 6.0, 0.2, ["NTF of the units first tested in each week" if NOACT[k] else f"grey = before · green = after {dm(ACT)}"], size=10, color=G3)
    f.section("NTF by station", x=6.77, w=6.0, unit="(Unit: %)")
    if NOACT[k]:                                                 # NTF by station and month
        srows = [["Station"] + [lb for lb, _, _ in MONTHS]]
        for sid in [s for s in SIDS if ST_LINE[s] == LINE_ID[line]]:
            vals = [stats(k, m0, m1, sid) for _, m0, m1 in MONTHS]
            if not any(v_["pairs"] for v_ in vals): continue
            srows.append([STN[sid]] + [pc_(v_["ntf"]) for v_ in vals])
        table(f.s, 6.77, yy, 6.0, srows, [1.25] + [4.75 / len(MONTHS)] * len(MONTHS), row_h=0.3, size=10,
              cell_fmt=lambda i, j, v: {"bold": True} if j == 0 else None, name=f"NTF station {k}")
    else:
        srows = [["Station", "Units B / A", "NTF before", "NTF after", "Δ"]]
        for sid in [s for s in SIDS if ST_LINE[s] == LINE_ID[line]]:
            b, a = stats(k, *BEF[k], sid), stats(k, *AFT[k], sid)
            if not b["pairs"] and not a["pairs"]: continue
            d_ = (a["ntf"] or 0) - (b["ntf"] or 0)
            srows.append([STN[sid], f"{num(b['pairs'])} / {num(a['pairs'])}", pc_(b["ntf"]), pc_(a["ntf"]), f"{'▲' if d_ > 0 else '▼'} {abs(d_):.2f}%"])
        table(f.s, 6.77, yy, 6.0, srows, [1.2, 1.4, 1.1, 1.1, 1.2], row_h=0.3, size=10,
              cell_fmt=lambda i, j, v: ({"bold": True} if j == 0 else {}) | ({"color": RED if v.startswith("▲") else GREEN} if j == 4 and i else {}),
              name=f"NTF station {k}")
    y3 = f.section(f"Top NTF NG items – {AFT[k][0]:%B}" if NOACT[k] else "Top NTF NG items – before vs after", y=yy + 2.7, w=6.0, unit="(Unit: % of units)")
    b, a = SB[k], SA[k]
    codes = sorted(set(b["items"]) | set(a["items"]), key=lambda c_: -max(b["items"].get(c_, 0) / max(b["pairs"], 1), a["items"].get(c_, 0) / max(a["pairs"], 1)))[:6]
    if NOACT[k]: codes = [c_ for c_, _ in sorted(a["items"].items(), key=lambda kv: -kv[1])]
    irows = [["NG step", "Station", "NG units", "NTF"]] if NOACT[k] else [["NG step", "Station", "Before", "After", "Δ"]]
    for c_ in codes[:5]:                                         # NTF of the NG step at its main station (as on page 2)
        src = a["item_st"].get(c_) or b["item_st"].get(c_)
        sid_c = max(src.items(), key=lambda kv: kv[1])[0]
        rb_, ra_ = rate(SB, k, c_, sid_c), rate(SA, k, c_, sid_c)
        irows.append([c_, STN[sid_c], num(a["items"].get(c_, 0)), f"{ra_:.2f}"] if NOACT[k] else [c_, STN[sid_c], f"{rb_:.2f}", f"{ra_:.2f}", f"{ra_ - rb_:+.2f}"])
    table(f.s, 0.53, y3, 6.0, irows, [2.85, 1.05, 1.05, 1.05] if NOACT[k] else [2.85, 0.95, 0.75, 0.75, 0.7], row_h=0.3, size=10,
          cell_fmt=lambda i, j, v: ({"align": PP_ALIGN.LEFT, "bold": True} if j == 0 else {}) | ({"color": RED if v.startswith("+") and v != "+0.00" else GREEN} if j == 4 and i else {}),
          name=f"NTF items {k}")
    f.section(f"Jigs with most NTF NG units ({AFT[k][0]:%B})" if NOACT[k] else "Jigs with most NTF NG units (after)", x=6.77, y=yy + 2.7, w=6.0, unit="(Unit: NG units)")
    jj = sorted(a["jigs"].items(), key=lambda kv: -kv[1][1])[:5]
    jrows = [["Jig", "NG units", "Main NG step"]]
    for (sid, ch), (_, n) in jj:
        main = max(((c_, d_.get((sid, ch), 0)) for c_, d_ in a["item_jig"].items()), key=lambda kv: kv[1], default=("–", 0))
        jrows.append([jname(sid, ch), num(n), f"{main[0]} ({main[1]})" if main[1] else "–"])
    table(f.s, 6.77, y3, 6.0, jrows, [2.55, 0.8, 2.65], row_h=0.3, size=10,
          cell_fmt=lambda i, j, v: {"align": PP_ALIGN.LEFT} if j in (0, 2) else None, name=f"NTF jigs {k}")

# ---- verification: one 'Verify Corrective Action' page per action of these models and lines (numbers as in the monthly report) ----
ALL_G = sorted(((n_, x) for n_, x in enumerate(IMP_ALL, 1) if (x["line"], x["model"]) in GROUPS),
               key=lambda t: (t[1]["model"], t[1]["line"], t[1]["date"], t[0]))
if ALL_G: verification_summary(S[11], ALL_G, f"{len(ALL_G)} improvements of these models and lines (ImprovementList.xlsx) · numbers as in the monthly report")
PCA_SLOTS = S[12:36]
PCA = [(n_, x) for n_, x in enumerate(IMP_ALL, 1) if (x["line"], x["model"]) in GROUPS and x["verdict"] != "Insufficient data"][:len(PCA_SLOTS)]
PCA.sort(key=lambda t: (t[1]["model"], t[1]["line"], t[1]["date"], t[0]))
for sl, (n_, x) in zip(PCA_SLOTS, PCA): pca_page(sl, n_, x)

# ---- future FCT improvement plan (each action backed by a finding of this report) ----
fp = Frame(S[38], "Future FCT Improvement Plan", f"Actions to keep NTF low on {NAME} · reasons taken from this report · PIC to be assigned")
def nums(lst): return ", ".join(f"#{n_}" for n_ in lst)
pin = [(n_, x) for n_, x in ALL_G if re.search(r"\bpins?\b|\bpads?\b", x["action"] or "", re.I)]
eff_pin = [n_ for n_, x in pin if x["verdict"].startswith("Effective")]
spikes = []
for n_, x in ALL_G:
    for nt in x["notes"]:
        m_ = re.match(r"(W\d+|\d{1,2}-[A-Z][a-z]{2}) increased to ([\d.]+)%: (Jig \d+)", nt)
        if m_: spikes.append(f"#{n_} {x['station']} {m_.group(3)} {m_.group(1)}")
newjob = [n_ for n_, x in ALL_G if any("new job" in nt for nt in x["notes"])]
inc = [(items[i], acts[i]) for i in range(len(items)) if items[i][5] == "Increased"]
inc_jigs = [re.sub(r" \(.*?\)", "", a_[2].replace("Check / clean pins of ", "")).replace(":", "") for _, a_ in inc if a_[2].startswith("Check")]
early = [n_ for n_, x in ALL_G if x["verdict"] != "Insufficient data" and (x["days_after"] or 0) < 28]
eff = [n_ for n_, x in ALL_G if x["verdict"].startswith("Effective")]
others = sorted({l for l in ["Line 6-1", "Line 6-2"]} - set())
plan = [
    ("Jig maintenance", "Clean pins and pads of every FID / RF jig weekly; replace pogo pins by test count (count per jig from PMSystem2); keep a PM record per jig",
     f"Pin / pad actions worked: {len(eff_pin)} of {len(pin)} Effective ({nums(eff_pin)})" if pin else "Prevent contact problems before they appear", "Weekly"),
    ("Jig monitoring", "Daily PMSystem2 check: one jig with ≥ 40% of the NTF NG units of its station → stop and check that jig",
     ("NG concentrated on one jig: " + ", ".join(inc_jigs)) if inc_jigs else "NTF NG concentrated on single jigs", "Daily"),
    ("Start-of-shift check", "Run a golden sample (1 OK + 1 NG) on every FCT jig at shift start and after any pin change",
     ("NG came back on one jig after the pin change: " + "; ".join(spikes[:3])) if spikes else "Contact problems appear on single jigs", "Every shift"),
    ("New program / job file", "On a new job file or program version: compare NTF by jig for the first 2 days before full release",
     f"Rises together with a new job file ({nums(newjob)})" if newjob else "New job files change the NG pattern", "Each release"),
    ("Program / limits", "Review limits and program with LGE for NG steps that increased without an action",
     "Increased: " + ", ".join(f"{it[2]} ({short(GROUPS[it[0]][1])} {it[0] is not None and GROUPS[it[0]][0]})" for it, _ in inc), "Once, then monthly"),
    ("Horizontal deployment", "Apply the Effective fixes (pin / pad replacement and cleaning) to the same stations of the other lines and models",
     f"{len(eff)} of {len(ALL_G)} actions Effective ({nums(eff)})" if ALL_G else "Pin / pad fixes worked on the NAD lines (see the NAD NTF report)", "Once"),
    ("Verification", "Every action into ImprovementList with its date; verify after 1 and 4 weeks in this report; review NTF by jig weekly",
     (f"Less than 4 weeks of data: {nums(early)}" if early else "All actions have 4 weeks of data") if ALL_G else "No action in ImprovementList yet for these models", "Weekly"),
]
nxt_ = TODAY + dt.timedelta(days=(4 - TODAY.weekday()) % 7 + 7)
yp = fp.section("Improvement actions", unit="(Due dates spread over the next month)")
prows = [["#", "Area", "Action", "Why (from this report)", "PIC", "Cycle", "Due"]]
for i, (area, act, why, cyc) in enumerate(plan, 1):
    d_ = nxt_ + dt.timedelta(days=7 * min(3, (i - 1) * 4 // len(plan)))
    prows.append([str(i), area, act, why, "", cyc, f"{dm(d_)} ({wk(d_)})"])
table(fp.s, 0.53, yp, 12.24, prows, [0.3, 1.25, 4.15, 4.05, 0.5, 0.95, 1.04], row_h=0.62, header_h=0.3, size=8,
      cell_fmt=lambda i, j, v: {"align": PP_ALIGN.LEFT} if j in (2, 3) else ({"bold": True} if j == 1 else None), name="FCT plan")
textbox(fp.s, 0.53, yp + 0.3 + 0.62 * len(plan) + 0.05, 12.24, 0.2,
        ["* NG rate / NTF by jig are available in PMSystem2 (pcb_ntf_summaries: NG step and jig of the first NG). Unit = one PCB at one station."], size=8, color=G3)

# ---- same model on two lines: how to bring the worse line to the better one (report month) ----
PAIR_SLIDE = None
if PAIR:
    m_, ks = PAIR
    MSTAT = {k: stats(k, MS, TODAY) for k in ks}
    kw = max(ks, key=lambda k: MSTAT[k]["ntf"] or 0); kb = min(ks, key=lambda k: MSTAT[k]["ntf"] or 99)
    Lw, Lb = GROUPS[kw][0], GROUPS[kb][0]; Rw, Rb = MSTAT[kw]["ntf"], MSTAT[kb]["ntf"]; Uw = MSTAT[kw]["pairs"]
    sid_of = lambda k, name: next((s_ for s_ in SIDS if STN[s_] == name and ST_LINE[s_] == LINE_ID[GROUPS[k][0]]), None)
    rowsP = []
    for name in sorted({STN[s_] for s_ in SIDS if ST_LINE[s_] == LINE_ID[Lw]}):
        sw, sb = sid_of(kw, name), sid_of(kb, name)
        if sw is None or sb is None: continue
        a_, b_ = stats(kw, MS, TODAY, sw), stats(kb, MS, TODAY, sb)
        if not a_["pairs"] or not b_["pairs"]: continue
        r1, r2 = a_["ntf"], b_["ntf"]; pts_ = (r1 - r2) * a_["pairs"] / Uw
        diff = sorted(((a_["items"].get(c, 0) / a_["pairs"] - b_["items"].get(c, 0) / b_["pairs"]) * 100, c) for c in set(a_["items"]) | set(b_["items"]))[::-1]
        code = diff[0][1] if diff and diff[0][0] > 0 else None
        cause, act, pic = [], [], []
        if code: cause.append(f"{code} {a_['items'].get(code, 0) * 100 / a_['pairs']:.2f}% vs {b_['items'].get(code, 0) * 100 / b_['pairs']:.2f}%")
        jj = sorted(a_["jigs"].items(), key=lambda kv: -kv[1][1])
        if jj and jj[0][1][1] * 100 >= 40 * max(a_["ng"], 1):
            (s_j, ch_j), (_, n_j) = jj[0]; nm, ip = JIG.get(ch_j, (str(ch_j), ""))
            jr = JT.get((LINE_ID[Lw], name, ch_j)); med = sorted(v[1] * 100 / v[0] for k_, v in JT.items() if k_[0] == LINE_ID[Lw] and k_[1] == name and v[0] >= 300)
            cause.append(f"{nm} = {n_j} of {a_['ng']} NG units ({n_j * 100 // max(a_['ng'], 1)}%)")
            act.append(f"Repair {nm} ({ip})"); pic.append("Maintenance")
        jw = max(JOBS[(LINE_ID[Lw], name)].items(), key=lambda kv: kv[1], default=("", 0))[0]
        jb = max(JOBS[(LINE_ID[Lb], name)].items(), key=lambda kv: kv[1], default=("", 0))[0]
        if jw and jb and jw != jb:
            cp = os.path.commonprefix([jw, jb]); cp = cp[:cp.rfind("_") + 1] if "_" in cp else cp
            tail = lambda j: re.sub(r"\.JOB$", "", j[len(cp):], flags=re.I) or "standard"
            cause.append(f"program …{tail(jw)} vs …{tail(jb)} on {Lb}"); act.append(f"Compare / align the program with {Lb}"); pic.append("Test eng. + LGE")
        if not act and code: act.append(f"Analyse NG logs of {code}; compare jig hardware with {Lb}"); pic.append("Test eng.")
        rowsP.append((pts_, name, r1, r2, "; ".join(cause) or "–", "; ".join(act) or "Keep", " / ".join(dict.fromkeys(pic)) or "–"))
    rowsP.sort(reverse=True)
    proj = Rw - sum(r[0] for r in rowsP if r[0] > 0)
    PAIR_SLIDE = S[37]
    fq = Frame(PAIR_SLIDE, f"{short(m_)}: {Lw} → {Lb} Level", f"NTF {dm(MS)} to {dm(TODAY - dt.timedelta(days=1))} (after the actions) · same model on both lines")
    yq = fq.section("NTF by station", w=5.9, unit="(Unit: % of units)")
    chq = column_chart(fq.s, 0.53, yq, 5.9, 1.95, [r[1] for r in rowsP], [(Lw, [round(r[2], 2) for r in rowsP]), (Lb, [round(r[3], 2) for r in rowsP])],
                       [RED, GREEN], fmt='0.0', gap=60, overlap=-10, lo=0, name="Pair NTF")
    chart_text(chq, 10)
    for s_ in chq.plots[0].series: s_.data_labels.font.size = Pt(10)
    chq.legend.font.size = Pt(10); chq.category_axis.tick_labels.font.size = Pt(10); chq.value_axis.tick_labels.font.size = Pt(10)
    fq.section("Key points", x=6.73, w=6.04)
    kq = [[("• ", {}), (f"{Lw} {Rw:.2f}% vs {Lb} {Rb:.2f}%: gap {Rw - Rb:.2f} points", {"bold": True})],
          [("• ", {}), ("Gap from " + ", ".join(f"{r[1]} {r[0]:+.2f}" for r in rowsP if r[0] > 0.05), {})],
          [("• ", {}), (f"Close these gaps → {Lw} ≈ ", {}), (f"{proj:.1f}%", {"bold": True, "color": GREEN}), (f" ({Lb} {Rb:.1f}%)", {})]]
    textbox(fq.s, 6.73, yq, 6.04, 1.95, kq, size=10, space_after=3, name="Pair key points")
    yt = fq.section("Root cause and action by station", y=yq + 2.12, unit="(PIC = role)")
    trows = [["Station", f"NTF {Lw[-3:]} / {Lb[-3:]}", "Root cause found", "Action", "PIC", "Expected"]]
    for pts_, name, r1, r2, cause, act, pic in rowsP:
        trows.append([name, f"{r1:.2f} / {r2:.2f}%", cause, act, pic, f"−{pts_:.1f} pt" if pts_ > 0.05 else "–"])
    th = min(0.62, (6.86 - yt - 0.34) / len(rowsP))
    table(fq.s, 0.53, yt, 12.24, trows, [1.0, 1.35, 4.6, 3.0, 1.3, 0.99], row_h=th, header_h=0.34, size=10,
          cell_fmt=lambda i, j, v: ({"align": PP_ALIGN.LEFT} if j in (2, 3) else {}) | ({"bold": True} if j == 0 else {}), name="Pair actions")
    for sh in fq.s.shapes:                                       # nothing below 10 pt on this page
        tfs = [sh.text_frame] if sh.has_text_frame else []
        if getattr(sh, "has_table", False) and sh.has_table: tfs = [c.text_frame for r in sh.table.rows for c in r.cells]
        for tf in tfs:
            for pp in tf.paragraphs:
                for r in pp.runs:
                    if r.font.size is not None and r.font.size.pt < 10: r.font.size = Pt(10)

# ---- end, drop unused, page numbers ----
strip_annotations(S[39])
keep = {id(S[0]), id(S[2]), id(S[36]), id(S[38]), id(S[39])} | ({id(S[11])} if ALL_G else set()) | ({id(PAIR_SLIDE)} if PAIR_SLIDE else set()) | {id(s) for s in DETAIL[:len(GROUPS)]} | {id(s) for s in PCA_SLOTS[:len(PCA)]}
lst = prs.slides._sldIdLst
for sl in S:
    if id(sl) in keep: continue
    for e in list(lst):
        if prs.part.related_part(e.rId) is sl.part: prs.part.drop_rel(e.rId); lst.remove(e)
# ---- monthly NTF trend of every model and line ----
TREND_SLIDE = S[36]
ft = Frame(TREND_SLIDE, "NTF Monthly Trend", f"{MONTHS[0][1]:%B} to {MONTHS[-1][1]:%B %Y} · NTF of the units first tested in each month")
yt_ = ft.section("NTF by month", unit="(Unit: % of units)")
MV = [[stats(k, m0, m1) for _, m0, m1 in MONTHS] for k in range(len(GROUPS))]
cht = line_chart(ft.s, 0.53, yt_, 12.24, 2.9, [lb for lb, _, _ in MONTHS],
                 [(gname(k), [round(v_["ntf"], 2) if v_["ntf"] is not None else None for v_ in MV[k]]) for k in range(len(GROUPS))],
                 [RED, VIOLET, GREEN, DARK, G3][:len(GROUPS)], fmt='0.00', lo=0, name="NTF monthly")
yt2 = ft.section("Figures by month", y=yt_ + 3.1, unit="(Unit: %, units)")
trows = [["Model · Line"] + [lb for lb, _, _ in MONTHS] + [f"Units {MONTHS[-1][0]}"]]
for k in range(len(GROUPS)):
    trows.append([gname(k)] + [pc_(v_["ntf"]) for v_ in MV[k]] + [num(MV[k][-1]["pairs"])])
table(ft.s, 0.53, yt2, 12.24, trows, [3.0] + [1.5] * len(MONTHS) + [1.74], row_h=0.32, size=10,
      cell_fmt=lambda i, j, v: {"bold": True} if j == 0 else None, name="NTF monthly table")
acts_m = [f"{short(x['model'])} {dm(x['date'])} {x['station']}" for x in IMP_ALL if (x["line"], x["model"]) in GROUPS]
textbox(ft.s, 0.53, yt2 + 0.32 * len(trows) + 0.06, 12.24, 0.3,
        [f"* {MONTHS[-1][0]} until {dm(TODAY - dt.timedelta(days=1))}. Actions: " + ("; ".join(acts_m) if acts_m else "none in ImprovementList")], size=10, color=G3)

if PAIR_SLIDE is not None:                                     # right after the NTF rate page
    lst_ = prs.slides._sldIdLst; ids_ = {prs.part.related_part(e.rId): e for e in lst_}
    el_ = ids_[PAIR_SLIDE.part]; lst_.remove(el_); ids_[S[2].part].addnext(el_)
lst_ = prs.slides._sldIdLst; ids_ = {prs.part.related_part(e.rId): e for e in lst_}   # monthly trend right after page 2
el_ = ids_[TREND_SLIDE.part]; lst_.remove(el_); ids_[S[2].part].addnext(el_)
for el in list(prs.part._element.iter("{http://schemas.microsoft.com/office/powerpoint/2010/main}sectionLst")):
    ext = el.getparent(); ext.getparent().remove(ext)
for idx, sl in enumerate(list(prs.slides), 1):
    for sh in sl.shapes:
        if sh.name.startswith("슬라이드 번호") and sh.has_text_frame and not sh._element.findall(".//" + qn("a:fld")) and sh.text_frame.paragraphs[0].runs:
            set_runs(sh, [str(idx)])
for sl in list(prs.slides)[1:]:                                  # readable on screen: nothing below 10 pt (cover table excluded)
    for sh in sl.shapes:
        tfs = [sh.text_frame] if sh.has_text_frame else []
        if getattr(sh, "has_table", False) and sh.has_table: tfs = [c.text_frame for r in sh.table.rows for c in r.cells]
        for tf in tfs:
            for pp in tf.paragraphs:
                for r in pp.runs:
                    if r.font.size is not None and 4 < r.font.size.pt < 10: r.font.size = Pt(10)
        if getattr(sh, "has_chart", False) and sh.has_chart:
            ch = sh.chart; ch.font.size = Pt(10)
            for pl in ch.plots:
                for se in pl.series:
                    try: se.data_labels.font.size = Pt(10)
                    except Exception: pass
            if ch.has_legend: ch.legend.font.size = Pt(10)
tmp = OUT + ".part"; prs.save(tmp); os.replace(tmp, OUT)
print("saved", OUT)
for k in range(len(GROUPS)): print(gname(k), "before", SB[k]["ng"], SB[k]["pairs"], pc_(SB[k]["ntf"]), "after", SA[k]["ng"], SA[k]["pairs"], pc_(SA[k]["ntf"]))
