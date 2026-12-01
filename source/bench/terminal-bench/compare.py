#!/usr/bin/env python3
import json
import random
import sys
from pathlib import Path

BOOTSTRAP_ROUNDS = 10000
SEED = 1


def load_job(folder: Path) -> dict:
    tasks: dict[str, list[float]] = {}
    infra: list[str] = []
    timeouts = 0
    for result_file in sorted(folder.glob("*/result.json")):
        trial = json.loads(result_file.read_text(encoding="utf-8"))
        name = trial.get("task_name") or result_file.parent.name.split("__")[0]
        rewards = (trial.get("verifier_result") or {}).get("rewards") or {}
        exception = (trial.get("exception_info") or {}).get("exception_type")
        if "reward" not in rewards:
            infra.append(f"{name} ({exception or 'no verifier result'})")
            continue
        if exception == "AgentTimeoutError":
            timeouts += 1
        tasks.setdefault(name, []).append(float(rewards["reward"]))
    return {"name": folder.name, "tasks": {t: sum(r) / len(r) for t, r in tasks.items()},
            "trials": sum(len(r) for r in tasks.values()), "infra": infra, "timeouts": timeouts}


def bootstrap(values: list[float]) -> tuple[float, float]:
    rng = random.Random(SEED)
    n = len(values)
    means = sorted(sum(rng.choice(values) for _ in range(n)) / n for _ in range(BOOTSTRAP_ROUNDS))
    return means[int(0.025 * BOOTSTRAP_ROUNDS)], means[int(0.975 * BOOTSTRAP_ROUNDS) - 1]


def pct(value: float) -> str:
    return f"{value * 100:.1f} %"


def summary(job: dict) -> None:
    scores = list(job["tasks"].values())
    print(f"{job['name']}")
    if not scores:
        print("  no scored trials")
    else:
        low, high = bootstrap(scores)
        print(f"  score {pct(sum(scores) / len(scores))}  (95 % range {pct(low)} - {pct(high)})")
        print(f"  {len(scores)} tasks, {job['trials']} trials, {job['timeouts']} hit the task time limit")
    if job["infra"]:
        print(f"  not scored (setup or Docker errors, rerun them): {', '.join(job['infra'])}")
    print()


def compare(a: dict, b: dict) -> None:
    common = sorted(set(a["tasks"]) & set(b["tasks"]))
    only_a = sorted(set(a["tasks"]) - set(b["tasks"]))
    only_b = sorted(set(b["tasks"]) - set(a["tasks"]))
    if only_a or only_b:
        print(f"tasks in one job only (left out below): {len(only_a)} in A, {len(only_b)} in B\n")
    if not common:
        print("no common tasks: nothing to compare")
        return
    diffs = [a["tasks"][t] - b["tasks"][t] for t in common]
    diff = sum(diffs) / len(diffs)
    low, high = bootstrap(diffs)
    print(f"on {len(common)} common tasks: A {pct(sum(a['tasks'][t] for t in common) / len(common))}, "
          f"B {pct(sum(b['tasks'][t] for t in common) / len(common))}")
    print(f"A - B = {diff * 100:+.1f} points  (95 % range {low * 100:+.1f} to {high * 100:+.1f})")
    if low > 0:
        print("verdict: A is better (the range is above 0)")
    elif high < 0:
        print("verdict: B is better (the range is below 0)")
    else:
        print("verdict: no clear difference (the range includes 0); run more tasks or more attempts (-k)")
    a_wins = [t for t in common if a["tasks"][t] > b["tasks"][t]]
    b_wins = [t for t in common if b["tasks"][t] > a["tasks"][t]]
    both = sum(1 for t in common if a["tasks"][t] == b["tasks"][t] and a["tasks"][t] > 0)
    neither = sum(1 for t in common if a["tasks"][t] == b["tasks"][t] == 0)
    print(f"\nsame result: {both} solved by both, {neither} by neither")
    print(f"A better on {len(a_wins)}: {', '.join(a_wins) or '-'}")
    print(f"B better on {len(b_wins)}: {', '.join(b_wins) or '-'}")


def main() -> int:
    if len(sys.argv) not in (2, 3) or sys.argv[1] in ("-h", "--help"):
        print("usage: compare.py <job folder A> [<job folder B>]\n"
              "One job: its score and 95 % range. Two jobs: both, then A - B on the tasks both ran, and per-task wins.")
        return 0 if len(sys.argv) == 2 else 1
    jobs = []
    for label, arg in zip("AB", sys.argv[1:]):
        folder = Path(arg).expanduser()
        if not folder.is_dir():
            print(f"error: {folder} is not a folder", file=sys.stderr)
            return 1
        job = load_job(folder)
        print(f"{label}: ", end="")
        summary(job)
        jobs.append(job)
    if len(jobs) == 2:
        compare(*jobs)
    return 0


if __name__ == "__main__":
    sys.exit(main())
