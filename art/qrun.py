r"""qrun.py [--max N] [--batch PREFIX]: draw jobs from the studio's LOCAL art queue (artgen-local\ninefall\queue) on the RTX 4070.

The owner, 2026-12-08: "queue the 4070 locally". Same queue folders and job format as artq.py (todo -> run -> done / fail,
pictures to artgen-local\ninefall\out\<batch>\<subject>-s<seed>.png with a .json beside), but every picture is drawn by
sd-cli, one process each, through artq_tw.draw_refs: the long-lived sd-server runs out of the 4070's memory when the picture
size changes (artq_tw.py's own note, and this project's 1024x1024 icons failed on it twice on 2026-12-08).
Only jobs whose batch starts with PREFIX (default "watchy") are taken, so Ninefall's own jobs are left to artq.py.
Run ONLY through the RAM gate, a few pictures a turn (qrun-loop.ps1):  heavy.ps1 9G watchy-art <python> -I qrun.py --max 6
Exit 0 all drawn, 1 a picture failed, 5 nothing to do.
"""
import json, os, shutil, sys, time

ART = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "artgen-local", "ninefall"))   # beside this repo
sys.path.insert(0, ART)
import artq      # noqa: E402  (paths and log)
import artq_tw   # noqa: E402  (draw_refs: the sd-cli call, one picture per process)

Q = artq.Q


def take(prefix):
    for name in sorted(f for f in os.listdir(os.path.join(Q, "todo")) if f.endswith(".json")):
        try:
            job = json.load(open(os.path.join(Q, "todo", name), encoding="utf-8"))
        except (OSError, ValueError):
            continue
        if not str(job.get("batch", "")).startswith(prefix):
            continue
        run = os.path.join(Q, "run", name)
        try:
            os.replace(os.path.join(Q, "todo", name), run)  # the claim: only a move that worked is ours
        except OSError:
            continue
        return name, job
    return None, None


def main():
    max_jobs = int(sys.argv[sys.argv.index("--max") + 1]) if "--max" in sys.argv else 6
    prefix = sys.argv[sys.argv.index("--batch") + 1] if "--batch" in sys.argv else "watchy"
    made = failed = 0
    while made + failed < max_jobs and not os.path.exists(os.path.join(artq.HERE, "STOP")):
        name, job = take(prefix)
        if not name:
            break
        d = os.path.join(artq.OUT, job["batch"]); os.makedirs(d, exist_ok=True)
        stem = f"{job['subject']}-s{job['seed']}"
        t0 = time.time()
        try:
            png = artq_tw.draw_refs(job, os.path.join(d, stem + ".png"))
            meta = dict(job, seconds=round(time.time() - t0, 1), model=artq_tw.MODEL, sampler="euler",
                        tool="stable-diffusion.cpp sd-cli (CUDA, RTX 4070 Laptop)", date=time.strftime("%Y-%m-%d"))
            json.dump(meta, open(os.path.join(d, stem + ".json"), "w", encoding="utf-8"), indent=2, ensure_ascii=False)
            shutil.move(os.path.join(Q, "run", name), os.path.join(Q, "done", name)); made += 1
            artq.log(f"qrun OK {time.time() - t0:5.0f} s  {job['batch']}/{stem}  ({len(png)} bytes)")
            print(f"OK   {time.time() - t0:5.0f} s  {stem}", flush=True)
        except Exception as e:
            failed += 1
            if job.get("retried"):
                shutil.move(os.path.join(Q, "run", name), os.path.join(Q, "fail", name))
            else:
                job["retried"] = 1
                json.dump(job, open(os.path.join(Q, "todo", name), "w", encoding="utf-8"), indent=2)
                os.remove(os.path.join(Q, "run", name))
            artq.log(f"qrun FAIL {name}: {e}")
            print(f"FAIL {stem}: {e}", flush=True)
            if failed >= 2:
                break
    return 5 if made + failed == 0 else (1 if failed else 0)


if __name__ == "__main__":
    sys.exit(main())
