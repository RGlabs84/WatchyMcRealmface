"""make_review.py <batch>: build the review page for an art batch, on the Ninefall model (the studio's rule for every art
choice: Ninefall\\art\\concepts\\batch1\\review\\index.html and artgen-local\\ninefall\\make_review.py).

Reads art/concepts/<batch>/prompts.tsv and out/*.png, converts the pictures to JPEG (quality 88, Windows' own
System.Drawing), and writes art/concepts/<batch>/review/index.html + img/. Same verdict buttons and the same db layout as
Ninefall (collection "picks", one doc per take: take, verdict, note, at), so verdicts are read back the same way.
Changes from the Ninefall page: whole pictures are shown (square icons are not cropped to 16:9), and icon subjects also
show the take at 64, 32 and 16 px, the sizes Windows really draws them.
"""
import csv, json, os, re, subprocess, sys

HERE = os.path.dirname(os.path.abspath(__file__))
TEMPLATE = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "ValheimMods", "Ninefall", "art", "concepts", "batch1", "review", "index.html"))   # the Ninefall template beside this repo
SEEDS = (11, 23, 37)
NAMES = {  # subject: (name, what it is for)
    "a-app-icon": ("App and tray icon", "Watchy McRealmface: the exe, the desktop shortcut and the tray (redrawn small and coloured by state)"),
    "b-mod-icon": ("Mod store icon", "RebootyMcRealmface: Thunderstore and Hexium icon, 256 px"),
    "c-readme-banner": ("README banner", "the top of the GitHub page"),
    "d-window-backdrop": ("Window backdrop", "behind the widget, under the cards (kept dark so the text stays readable)"),
}
CARRIED = {  # batch: [(from batch, subject, [seeds], name)]: earlier takes shown again because no verdict was saved for them
    "batch4": [("batch2", "a-app-icon", [11], "The icon picked in batch 2, for comparison"),
               ("batch3", "c-readme-banner", [11, 23, 37], "README banner, batch 3 (horn raised)"),
               ("batch2", "c-readme-banner", [23, 37], "README banner, batch 2's two without a verdict")],
    "batch3": [("batch2", "c-readme-banner", [23, 37], "Batch 2 README banner, the two without a verdict")],
    "batch2": [("batch1", "a-app-icon", [23, 37], "Batch 1 app icon, again"), ("batch1", "b-mod-icon", [23, 37], "Batch 1 mod icon, again"),
               ("batch1", "c-readme-banner", [11, 23], "Batch 1 README banner, again"), ("batch1", "d-window-backdrop", [11, 37], "Batch 1 backdrop, again")],
}
CARRIED_NOTE = "No verdict was saved for these on the batch 1 page (it may have been stale), so they are asked again here."

BATCHES = {  # batch: (title, lede, {subject: (name, what it is for, quoting the owner's note it answers)})
    "batch4": ("Watchy McRealmface: review all (icon redo and banner)",
               "Everything still open, on one page. The app icon again, from your note: “i ment noodles as a reference, the icon i "
               "picked doesnt really read at small scale”. Four ideas in NoodlesMcDoodles' comic style, three takes each, built to read at "
               "16 to 32 px; every one is shown at 64, 32 and 16 px on dark and light. The batch 2 pick is beside them. Then the README "
               "banners. For every take choose <b>Pick</b>, <b>Reject</b> or <b>Change</b>.",
               {"a1-icon-spyglass-face": ("App icon idea 1: spyglass face", "A Viking face filling the frame, eye to a spyglass. Seen before publishing: strong large; at 16 px it turns into an orange blob with a grey top."),
                "a2-icon-watch-eye": ("App icon idea 2: the watching eye", "One big eye under a horned helmet, its iris a radar ring with a heartbeat. Seen before publishing: reads best of the four at 16 and 32 px."),
                "a3-icon-server-viking": ("App icon idea 3: Viking and server", "Closest to NoodlesMcDoodles: a Viking hugging a little server with a heartbeat. Seen before publishing: the funniest large, the busiest small."),
                "a4-icon-helmet-heartbeat": ("App icon idea 4: helmet heartbeat", "The simplest: a horned helmet with a heartbeat line across it. Seen before publishing: reads well small; less character than the others. All takes have white corners outside the rounded square, which would be cut away.")}),
    "batch3": ("Watchy McRealmface: art batch 3 (README banner)",
               "The README banner again, from your note on batch 2's s11, drawn on the RTX 4070 (FLUX klein). Three new takes, and "
               "batch 2's other two banners, which had no verdict. For every take choose <b>Pick</b>, <b>Reject</b> or <b>Change</b>.",
               {"c-readme-banner": ("README banner", "Your note on batch 2 s11: “horn placement”. Now the horn is raised to his lips and blown, its bell to the sky. Seen before publishing: the horn reads clearly in all three, but it looks more like a brass trumpet than a curved animal horn.")}),
    "batch1": ("Watchy McRealmface: art batch 1",
               "The art for Watchy McRealmface and its server mod RebootyMcRealmface, drawn on the RTX 4070 (FLUX klein). "
               "Three takes each. For every take choose <b>Pick</b>, <b>Reject</b> or <b>Change</b>, and say what to change. "
               "Only picked takes are committed to the repository and go into the app.", {}),
    "batch2": ("Watchy McRealmface: art batch 2 (redo)",
               "The redo of batch 1, from your notes, drawn on the RTX 4070 (FLUX klein). Three takes each. The backdrops are a "
               "<b>pack</b>: pick every one you want offered in the app (batch 1's s23 is already in it), and the app gets a "
               "backdrop chooser. For every take choose <b>Pick</b>, <b>Reject</b> or <b>Change</b>.",
               {
                   "a-app-icon": ("App and tray icon", "Your note on batch 1: “something along the lines of NoodlesMcdoodles”. Read as a goofy cartoon doodle Viking. Seen before publishing: the white corners would be cut away to the circle for the icon."),
                   "b-mod-icon": ("Mod store icon", "Your note: “play on a literal Ram(baaaaa) and a shield, some kind of status element”. A ram behind a shield whose face is a memory gauge. Seen before publishing: all three drew two rams, not one."),
                   "c-readme-banner": ("README banner", "Your note on s37: “proportioning, and loose the rainbow”. True proportions, a clifftop instead of the bridge. Seen before publishing: the horn reads more like a bow in all three."),
                   "d01-longship": ("Backdrop pack: longship", "For the pack, with batch 1's s23 (your note: “this plus 6 other nordic/viking choices”). Seen before publishing: some backdrops have a fake window bar with coloured dots drawn at the very top; that strip would be cropped off."),
                   "d02-mead-hall": ("Backdrop pack: mead hall", "For the pack."),
                   "d03-runestones": ("Backdrop pack: runestones", "For the pack."),
                   "d04-world-tree": ("Backdrop pack: world tree", "For the pack."),
                   "d05-mountain-forge": ("Backdrop pack: mountain forge", "For the pack."),
                   "d06-valhalla": ("Backdrop pack: Valhalla", "For the pack."),
               }),
}


def main(batch):
    d = os.path.join(HERE, "concepts", batch)
    rows = list(csv.DictReader(open(os.path.join(d, "prompts.tsv"), encoding="utf-8"), delimiter="\t"))
    src, dst = os.path.join(d, "out"), os.path.join(d, "review")
    img = os.path.join(dst, "img"); os.makedirs(img, exist_ok=True)
    pngs = sorted(f for f in os.listdir(src) if f.endswith(".png")) if os.path.isdir(src) else []
    todo = [(os.path.join(src, f), os.path.join(img, f[:-4] + ".jpg")) for f in pngs
            if not os.path.exists(os.path.join(img, f[:-4] + ".jpg")) or os.path.getmtime(os.path.join(img, f[:-4] + ".jpg")) < os.path.getmtime(os.path.join(src, f))]
    if todo:
        ps = ("Add-Type -AssemblyName System.Drawing; $c=[System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders()|?{$_.MimeType -eq 'image/jpeg'};"
              "$p=New-Object System.Drawing.Imaging.EncoderParameters 1; $p.Param[0]=New-Object System.Drawing.Imaging.EncoderParameter([System.Drawing.Imaging.Encoder]::Quality,[long]88);")
        ps += "".join(f"$i=[System.Drawing.Image]::FromFile('{a}'); $i.Save('{b}',$c,$p); $i.Dispose();" for a, b in todo)
        subprocess.run(["powershell", "-NoProfile", "-Command", ps], check=True)
    TITLE, LEDE, names = BATCHES[batch]
    names = names or NAMES
    groups = [[r["subject"], *names.get(r["subject"], (r["subject"], "")), f"{r['width']}/{r['height']}", "icon" in r["subject"], list(SEEDS)] for r in rows]
    carried = []
    for frm, subj, seeds, title in CARRIED.get(batch, []):
        fsrc = os.path.join(HERE, "concepts", frm, "out")
        frows = {r["subject"]: r for r in csv.DictReader(open(os.path.join(HERE, "concepts", frm, "prompts.tsv"), encoding="utf-8"), delimiter="	")}
        r = frows[subj]
        key = f"{frm[-1]}-{subj}"   # e.g. "1-a-app-icon": its own db docs, apart from this batch's
        groups.append([key, title, CARRIED_NOTE if "without" in title else "Shown again beside the new takes.", f"{r['width']}/{r['height']}", "icon" in subj, seeds])
        for sd in seeds:
            carried.append((os.path.join(fsrc, f"{subj}-s{sd}.png"), os.path.join(img, f"{key}-s{sd}.jpg"), os.path.join(fsrc, f"{subj}-s{sd}.json"), f"{key}-s{sd}"))
        rows.append({"subject": key, "prompt": r["prompt"], "width": r["width"], "height": r["height"]})
    prompts = {r["subject"]: r["prompt"] for r in rows}
    facts = {}
    for f in pngs:
        try:
            m = json.load(open(os.path.join(src, f[:-4] + ".json"), encoding="utf-8"))
            facts[f[:-4]] = f"{m.get('width')}x{m.get('height')}, {m.get('seconds')} s, {m.get('date', '2026-12-08')}"
        except (OSError, ValueError):
            facts[f[:-4]] = ""
    # the carried takes: converted the same way, under their own keys, with their own facts
    conv = [(a2, b2) for a2, b2, _, _ in carried if not os.path.exists(b2) or os.path.getmtime(b2) < os.path.getmtime(a2)]
    if conv:
        ps = ("Add-Type -AssemblyName System.Drawing; $c=[System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders()|?{$_.MimeType -eq 'image/jpeg'};"
              "$p=New-Object System.Drawing.Imaging.EncoderParameters 1; $p.Param[0]=New-Object System.Drawing.Imaging.EncoderParameter([System.Drawing.Imaging.Encoder]::Quality,[long]88);")
        ps += "".join(f"$i=[System.Drawing.Image]::FromFile('{a2}'); $i.Save('{b2}',$c,$p); $i.Dispose();" for a2, b2 in conv)
        subprocess.run(["powershell", "-NoProfile", "-Command", ps], check=True)
    for _, _, meta, key in carried:
        try:
            m = json.load(open(meta, encoding="utf-8"))
            facts[key] = f"{m.get('width')}x{m.get('height')}, {m.get('seconds')} s, {m.get('date', '2026-12-08')} (batch 1)"
        except (OSError, ValueError):
            facts[key] = "batch 1"
    total = sum(len(g[5]) for g in groups)
    s = open(TEMPLATE, encoding="utf-8").read()
    s = s.replace("<title>Ninefall concept batch 1</title>", f"<title>{TITLE}</title><meta name=\"claude:search\" content=\"An art review board: rows of painted app icons, a banner and a backdrop for a Norse-themed Windows widget, three takes per subject, each with Pick, Reject and Change buttons and a note box.\">")
    s = s.replace("<h1>Ninefall: concept batch 1</h1>", f"<h1>{TITLE}</h1>")
    s = re.sub(r'<p class="lede">.*?</p>', lambda _m: f'<p class="lede">{LEDE}</p>', s, flags=re.S)
    s = re.sub(r"const REALMS=\[.*?\]\];", "const REALMS=" + json.dumps(groups, ensure_ascii=False).replace("<", "\\u003c") + ";", s, flags=re.S)
    s = re.sub(r'(<script type="application/json" id="prompts">).*?(</script>)', lambda m: m.group(1) + json.dumps(prompts, ensure_ascii=False).replace("<", "\\u003c") + m.group(2), s, flags=re.S)
    s = s.replace("${30-v.filter(Boolean).length}</b>of 30 still open", f"${{{total}-v.filter(Boolean).length}}</b>of {total} still open")
    s = s.replace("Still being made on the MI25s", "Still being drawn")
    s = s.replace("Gate 0 of the Ninefall art pipeline (docs/CONCEPT-PIPELINE.md). Generated pictures; prompts shown under each realm.",
                  "Review page on the Ninefall model. Generated pictures; the prompt is under each subject.")
    s = s.replace("REALMS.map(([k,name,slot],ri)=>", "REALMS.map(([k,name,slot,ratio,icon,seeds],ri)=>")
    s = s.replace("${SEEDS.map((s,i)=>{const id=", "${(seeds||SEEDS).map((s,i)=>{const id=", 1)
    # whole pictures, each at its own shape
    s = s.replace(".plate img{display:block;width:100%;aspect-ratio:16/9;object-fit:cover;background:#000;cursor:zoom-in}",
                  ".plate img{display:block;width:100%;object-fit:contain;background:#000;cursor:zoom-in}"
                  ".smalls{display:flex;gap:14px;align-items:end;padding:10px 14px 0;color:var(--mute);font-size:12px}"
                  ".smalls figure{margin:0;display:flex;flex-direction:column;align-items:center;gap:4px}"
                  ".smalls .on{display:flex;gap:6px;align-items:end;padding:6px;border-radius:4px}"
                  ".smalls .dark{background:#202020}.smalls .light{background:#f3f3f3}")
    s = s.replace('<img src="img/${key}.jpg" alt="${esc(name)} take ${id}" loading="lazy" data-key="${key}">',
                  '<img src="img/${key}.jpg" alt="${esc(name)} take ${id}" loading="lazy" data-key="${key}" style="aspect-ratio:${ratio}">'
                  '${icon?`<div class="smalls" aria-label="Take ${id} at real sizes">${["dark","light"].map(t=>`<figure><div class="on ${t}">${[64,32,16].map(z=>`<img src="img/${key}.jpg" alt="" width="${z}" height="${z}" style="width:${z}px;height:${z}px;cursor:default">`).join("")}</div><figcaption>64, 32, 16 px on ${t}</figcaption></figure>`).join("")}</div>`:""}')
    s = s.replace('.plate{flex:0 0 min(86vw,620px);', '.plate{flex:0 0 min(86vw,560px);')
    # Dynamic Review Standard v1 (libs-Tools DYNAMIC-REVIEW-STANDARD-v1.md): dark always, one palette (the Nordic one), a Copy
    # verdicts fallback, the database banner after about 15 s, the facts per take. The added script is review-extra.js beside this file.
    # the template is dark already (Ninefall's, since the standard); only its palette is swapped for the Nordic one
    s, n = re.subn(r":root,:root\[data-theme\]\{color-scheme:dark;[^}]*\}",
                   ":root,:root[data-theme]{color-scheme:dark;--bg:#0a0f15;--card:#141b23;--ink:#e9dfc8;--mute:#9a927f;--line:#2c3743;--pick:#7a4fb0;--rej:#a3403a;--chg:#a87a1c;--gold:#d2ab54}",
                   s, count=1)
    assert n == 1, "the template's palette line changed: update make_review.py"
    s = s.replace('h1,h2{font-family:"Cormorant Garamond",Georgia,serif;', 'h1,h2{color:var(--gold);font-family:"Cormorant Garamond",Georgia,serif;')
    s = s.replace("light-dark(#dcd8d1,#0b0a0c)", "#0b1015").replace("light-dark(#fff3d6,#2b2414)", "#2b2414")
    s = s.replace('<div class="tally" id="tally"></div>',
                  '<div class="tally" id="tally"></div><button id="copyv" type="button" class="copyv">Copy verdicts</button><span id="copied" class="note"></span>')
    s = s.replace("</style>", '.copyv{margin-top:14px;min-height:44px;padding:0 16px;border-radius:4px;border:1px solid var(--line);background:var(--card);'
                  'color:var(--ink);font:600 15px "Source Sans 3",sans-serif;cursor:pointer}.facts{font-size:13px;color:var(--mute)}'
                  'pre.copied{white-space:pre-wrap;font-size:13px}</style>', 1)
    s = s.replace("Verdicts cannot be saved in this view (not signed in, or the page's storage is unavailable). Tell Claude your picks in the chat instead, by take number.",
                  "Verdicts cannot be saved in this view: open the page on claude.ai while signed in. Or press Copy verdicts and paste them in the chat.")
    s = s.replace("const timer=setTimeout(warn,10000);", "const timer=setTimeout(warn,15000);")
    s = s.replace('<div class="id">Take ${id} <span class="note">seed ${s}</span></div>',
                  '<div class="id">Take ${id} <span class="note">seed ${s}</span></div><div class="facts">FLUX klein Q8_0, 16 steps, RTX 4070 · ${esc(FACTS[key]||"")}</div>')
    s = s.replace("const PROMPTS=JSON.parse(", "const FACTS=" + json.dumps(facts) + ";const PROMPTS=JSON.parse(", 1)
    extra = open(os.path.join(HERE, "review-extra.js"), encoding="utf-8").read()
    s = s.replace("const warn=()=>{", extra + "\nconst warn=()=>{", 1)
    open(os.path.join(dst, "index.html"), "w", encoding="utf-8", newline="\n").write(s)
    print(f"{batch}: {len(groups)} subjects, {total} takes, {len(pngs)} pictures ({len(todo)} converted) -> {dst}")


if __name__ == "__main__":
    main(sys.argv[1])
