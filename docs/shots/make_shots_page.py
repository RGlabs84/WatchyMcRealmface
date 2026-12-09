# Builds docs/shots/review/index.html: the Dynamic Review Standard page for the app's pictures (one card per shot,
# Approve / Retake / Change and a note, verdicts in the page's db, collection "picks"). Style copied from the art review page.
import html, json, os, re, shutil

HERE = os.path.dirname(os.path.abspath(__file__))
ART = os.path.normpath(os.path.join(HERE, "..", "..", "art", "concepts", "batch4", "review", "index.html"))
OUT = os.path.join(HERE, "review")
GROUPS = [
    ("The app", "Watchy McRealmface 1.2 drawing its demo realms (made-up names, not our servers). Drawn by the app itself (--snapshot).", [
        ("app-01-players-online", "Ironvale open: two warriors in the hall, live uptime and memory, the restart rule under them"),
        ("app-02-restart-countdown", "Frostmere and Emberfall due: empty, counting down to the restart"),
        ("app-03-restarting", "Emberfall going to rest (stopping), runestones backdrop"),
        ("app-04-back-up", "Emberfall back up on a fresh run, every hall closed"),
        ("app-05-realms-window", "The new Realms window: add, edit, remove (SSH, FTP, Steam query)"),
    ]),
    ("Its notifications", "Real Windows notifications from the app's demo, captured from the screen's corner.", [
        ("app-06-notice-will-restart", "Before: a realm will restart soon"),
        ("app-07-notice-restarting", "During: the realm is restarting"),
        ("app-08-notice-back-up", "After: the realm is back up"),
    ]),
]

src = open(ART, encoding="utf-8").read()
style = re.search(r"<style>.*?</style>", src, re.S).group(0)
script = re.search(r"<script>\n\{\n(.*)\n\}\n</script>", src, re.S).group(1)
# the art page's card builder is replaced; its saving, tally, copy and zoom code is kept as is
script = script[script.index("root.querySelectorAll(\".plate img\")"):]
script = script.replace('<b>${n("pick")}</b>picked', '<b>${n("pick")}</b>approved').replace('<b>${n("reject")}</b>rejected', '<b>${n("reject")}</b>to retake')
script = script.replace('w.textContent="Still being drawn"', 'w.textContent="Picture missing"')

os.makedirs(os.path.join(OUT, "img"), exist_ok=True)
cards, n = [], 0
for gi, (title, lede, shots) in enumerate(GROUPS):
    plates = []
    for key, caption in shots:
        n += 1
        shutil.copyfile(os.path.join(HERE, key + ".png"), os.path.join(OUT, "img", key + ".png"))
        plates.append(f'''
  <article class="plate" id="p-{key}" data-key="{key}" data-id="{n}">
   <img src="img/{key}.png" alt="{html.escape(caption)}" loading="lazy" data-key="{key}">
   <div class="meta"><div class="id">{n}. {html.escape(caption)}</div>
    <div class="vs" role="group" aria-label="Verdict for picture {n}">
     <button data-v="pick" aria-pressed="false">Approve</button><button data-v="reject" aria-pressed="false">Retake</button><button data-v="change" aria-pressed="false">Change</button></div>
    <textarea placeholder="What to change, or why (optional)" aria-label="Note for picture {n}"></textarea>
    <div class="saved"></div></div></article>''')
    cards.append(f'''<section class="band realm" id="g{gi}">
 <header><h2>{html.escape(title)}</h2><span class="slot">{html.escape(lede)}</span></header>
 <div class="strip" id="s-g{gi}">{"".join(plates)}</div>
 <div class="nav"><button data-dir="-1" data-s="s-g{gi}" aria-label="Previous picture">‹</button><button data-dir="1" data-s="s-g{gi}" aria-label="Next picture">›</button></div>
</section>''')

page = f'''<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Watchy McRealmface: app and notification shots</title><meta name="claude:search" content="A review board of screenshots of a Norse-themed Windows tray widget for Valheim servers and its Windows notifications, each with Approve, Retake and Change buttons and a note box.">
<link rel="preconnect" href="https://fonts.googleapis.com">
<link href="https://fonts.googleapis.com/css2?family=Cormorant+Garamond:wght@600;700&family=Source+Sans+3:wght@400;600&display=swap" rel="stylesheet">
{style}
</head>
<body>
<section class="band">
  <h1>Watchy McRealmface: app and notification shots</h1>
  <p class="lede">{n} pictures of the working app and its Windows notifications, for the README and the store page. Approve each one, or say what to retake or change. Every realm name is made up: none of our servers appear.</p>
  <div class="tally" id="tally"></div>
  <div class="tools"><button type="button" id="copyv">Copy verdicts</button><span class="saved" id="copymsg" role="status"></span></div>
  <textarea id="copyout" readonly aria-label="Verdicts as text, to paste in the chat"></textarea>
  <div class="warn" id="warn" role="alert"></div>
</section>
<main id="realms">
{"".join(cards)}
</main>
<section class="band note">Review page under the Dynamic Review Standard. Click a picture to see it full size.</section>
<dialog id="zoom"><img id="zoomimg" alt=""></dialog>
<script>
{{
const esc=s=>String(s).replace(/[&<>"']/g,c=>({{"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"}}[c]));
const state={{}};
const root=document.getElementById("realms");
{script}
}}
</script>
</body>
</html>
'''
open(os.path.join(OUT, "index.html"), "w", encoding="utf-8", newline="\n").write(page)
print(f"{n} shots -> {OUT}")
