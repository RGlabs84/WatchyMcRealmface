"""gen.py <batch>: draw art/concepts/<batch>/prompts.tsv on this PC's RTX 4070, three takes per subject (seeds 11, 23, 37).

Uses the studio's local image server (artgen-local: stable-diffusion.cpp sd-server, FLUX klein Q8_0) through its own
artq.start_server / artq.draw, so the model settings are the same as Ninefall's. Pictures and their .json (prompt, seed,
model, seconds) go to art/concepts/<batch>/out/. A picture already there is skipped, so a stopped run picks up where it left.
Run ONLY through the RAM gate (the image server takes most of the machine):
  heavy.ps1 9G watchy-art <python> -I gen.py batch1
"""
import csv, json, os, sys, time

ART = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "artgen-local", "ninefall"))   # beside this repo
sys.path.insert(0, ART)
import artq  # noqa: E402

SEEDS = (11, 23, 37)
HERE = os.path.dirname(os.path.abspath(__file__))


def main(batch):
    d = os.path.join(HERE, "concepts", batch)
    out = os.path.join(d, "out"); os.makedirs(out, exist_ok=True)
    rows = list(csv.DictReader(open(os.path.join(d, "prompts.tsv"), encoding="utf-8"), delimiter="\t"))
    jobs = [(r, s) for r in rows for s in SEEDS if not os.path.exists(os.path.join(out, f"{r['subject']}-s{s}.png"))]
    print(f"{batch}: {len(jobs)} of {len(rows) * len(SEEDS)} takes to draw", flush=True)
    if not jobs:
        return 0
    # The server sizes its compute graph for the picture size it starts with and refuses a taller or wider one
    # (measured 2026-12-08: 1024x1024 failed on a 1536x864 server, "allocated capacity check"), so it is started once per size.
    bad = 0
    for size in dict.fromkeys((int(r["width"]), int(r["height"])) for r, _ in jobs):
        code = draw_size(out, [(r, s) for r, s in jobs if (int(r["width"]), int(r["height"])) == size], size)
        if code == 3:
            return 3
        bad += code
    return 1 if bad else 0


def draw_size(out, jobs, size):
    p = artq.start_server(*size)
    bad = 0
    try:
        for r, seed in jobs:
            stem = f"{r['subject']}-s{seed}"
            job = {"prompt": r["prompt"], "seed": seed, "width": int(r["width"]), "height": int(r["height"])}
            t0 = time.time()
            try:
                png = artq.draw(job)
            except Exception as e:
                bad += 1
                print(f"FAIL {stem}: {e}", flush=True)
                if p.poll() is not None:
                    print("the image server died; stopping", flush=True)
                    return 3
                continue
            open(os.path.join(out, stem + ".png"), "wb").write(png)
            json.dump(dict(job, subject=r["subject"], seconds=round(time.time() - t0, 1), model=artq_model(), date=time.strftime("%Y-%m-%d")),
                      open(os.path.join(out, stem + ".json"), "w", encoding="utf-8"), indent=2)
            print(f"OK   {time.time() - t0:5.0f} s  {stem}", flush=True)
    finally:
        p.terminate()
        try:
            p.wait(30)
        except Exception:
            p.kill()
    return 1 if bad else 0


def artq_model():
    return "FLUX klein Q8_0 + flux2 VAE, Qwen3-VL-4B text encoder; stable-diffusion.cpp sd-server, RTX 4070 Laptop, euler 16 steps"


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
