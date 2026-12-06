"""Measures MediaSorter's semantic search against a hand-labelled query set.

queries.json:
    {"root": "D:/Photos/test-set",
     "queries": [{"query": "a dog on the beach", "relevant": ["2019/dog1.jpg", "2019/dog2.jpg"]}, ...]}

Usage: python eval_search.py queries.json [--exe path/to/mediasorter.exe] [--k 1 5 10]
"""
import argparse
import json
import subprocess
from pathlib import PurePath


def search(exe: str, root: str, query: str, top: int) -> list[str]:
    out = subprocess.run([exe, "search", root, query, "--top", str(top), "--json"],
                         capture_output=True, text=True, check=True).stdout
    return [PurePath(hit["Path"]).as_posix() for hit in json.loads(out)]


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("queries")
    parser.add_argument("--exe", default="mediasorter")
    parser.add_argument("--k", type=int, nargs="+", default=[1, 5, 10])
    args = parser.parse_args()

    spec = json.load(open(args.queries, encoding="utf-8"))
    top = max(args.k)
    recall = {k: 0.0 for k in args.k}
    precision = {k: 0.0 for k in args.k}
    mrr = 0.0

    for q in spec["queries"]:
        relevant = {PurePath(p).as_posix() for p in q["relevant"]}
        hits = search(args.exe, spec["root"], q["query"], top)
        for k in args.k:
            found = len(relevant.intersection(hits[:k]))
            recall[k] += found / len(relevant)
            precision[k] += found / k
        rank = next((i + 1 for i, h in enumerate(hits) if h in relevant), None)
        mrr += 1 / rank if rank else 0.0
        print(f"{q['query']!r:40} first relevant at rank {rank or '-'}")

    n = len(spec["queries"])
    print()
    for k in args.k:
        print(f"recall@{k:<3} {recall[k] / n:.3f}   precision@{k:<3} {precision[k] / n:.3f}")
    print(f"MRR        {mrr / n:.3f}   ({n} queries)")


if __name__ == "__main__":
    main()
