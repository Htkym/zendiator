import argparse
import hashlib
import json
import math
import runpy
import sys
from pathlib import Path
from statistics import mean, median


root = Path(__file__).resolve().parents[4]
bench = root / "benchmarks"
analyzer = runpy.run_path(str(bench / "Zendiator.V21Benchmarks/analyze.py"))
targets = analyzer["TARGETS"]
read = analyzer["read"]
require = analyzer["require"]


def spec(runtime):
    require(runtime.startswith(("10.", "11.")), runtime)
    reference = read(root / "docs/benchmarks/2.1.0/measurements.json")["measurements"]
    criteria = {}
    for key, (ns, size) in targets.items():
        criteria[key] = {"ns": ns, "bytes": size, "count": reference[key]["count"],
                         "checksum": reference[key]["checksum"], "candidateOnly": key not in analyzer["BASELINE"]}
    require(len(criteria) == 14 and sum(v["bytes"] is not None for v in criteria.values()) == 12, "Target coverage")
    return {"runtime": runtime, "pairs": 8, "warmups": 8, "criteria": criteria}


def unions(directory, runtime):
    samples = {"registered-union-create-send": [], "attributed-union-create-send": []}
    profiles = set()
    for i in range(1, 9):
        report = read(directory / f"{i}.json")
        profiles.add((report["OS"], report["Frequency"]))
        require(report["Runtime"] == runtime and report["Version"] == "2.1.0.0" and not report["ValidateOnly"]
                and report["Architecture"] == "X64" and report["Affinity"] == 15
                and type(report["Frequency"]) is int and report["Frequency"] > 0, f"Unexpected union profile in process {i}")
        require(sorted(x["Case"] for x in report["Samples"]) == sorted(samples), i)
        for row in report["Samples"]:
            case = row["Case"]
            warm = [x for x in report["Warmups"] if x["Case"] == case]
            require(len(warm) == 8 and all(x["Count"] == 16_000_000 and x["Checksum"] == -16_000_000
                                           for x in [row, *warm]), f"{case} work in process {i}")
            require(type(row["ElapsedTicks"]) is int and row["ElapsedTicks"] > 0, f"{case} timing in process {i}")
            require(type(row["TotalBytes"]) is int and row["TotalBytes"] == 0, f"{case} allocation in process {i}")
            samples[case].append(row["ElapsedTicks"] * 1e9 / report["Frequency"] / row["Count"])
    require(len(profiles) == 1, "Union measurement environment changed")
    results = {k: median(v) for k, v in samples.items()}
    require(max(results.values()) <= targets["request-union-inline"][0], results)
    return {"runtime": runtime, "medianNs": results, "maxTotalBytes": 0}


def competition(path, sha):
    matrix = (bench / "representative.json").read_bytes().replace(b"\r\n", b"\n")
    expected = json.loads(matrix)
    digests = {hashlib.sha256(content).hexdigest() for content in (matrix, matrix.replace(b"\n", b"\r\n"))}
    data = read(path)
    require(data["candidate"]["commit"] == sha and len(sha) == 40, "Comparison belongs to a different commit")
    require(data["conditions"]["order"] == ["forward", "reverse"] * 3, "Expected six alternating processes")
    libraries = set(data["libraries"])
    require(len(libraries) == 6 and len(expected) == 83, "Unexpected library or workload count")
    require(len(data["runs"]) == 2, "Expected a separate run for each runtime")
    for field in ("sessionId", "pairedSha256"):
        identities = {run[field].lower() for run in data["runs"] if isinstance(run[field], str)}
        require(len(identities) == 2 and all(identities), f"Expected distinct {field} values for both runtimes")
    runtimes = {}
    for run in data["runs"]:
        runtime = run["runtime"]
        require(run["revision"] == sha, f"Unexpected revision for {runtime}")
        require(run["observations"] == len(expected) * 6 and run["processorAffinity"] == 15, f"Unexpected protocol for {runtime}")
        require(run["matrixSha256"]["custom"].lower() in digests, f"Workload matrix mismatch for {runtime}")
        require(runtime not in runtimes, "Duplicate runtime")
        remaining = expected.copy()
        groups = {}
        for row in run["results"]:
            case = row["Case"]
            remaining.remove(case)
            key, library = tuple(row["ComparisonKey"]), row["Library"]
            suffix = key[0]
            token = "MediatR" if library == "MediatRHistorical" and suffix == "ShortCircuit" else library
            expected_type = f"H{token}Benchmarks" if suffix == "Hooks" else token + suffix
            require(case["Type"] == expected_type and library in libraries and
                    key[1:] == tuple(case.get(k) for k in ("Method", "Lifetime", "Count", "Asynchronous")), case)
            scores = groups.setdefault(key, {})
            require(library not in scores and all(len(row[k]) == 6 for k in ("meansNs", "operations", "allocatedTotals")), case)
            require(all(type(t) in (int, float) and math.isfinite(t) and t > 0 for t in row["meansNs"])
                    and all(type(n) is int and n > 0 for n in row["operations"])
                    and all(type(b) is int and b >= 0 for b in row["allocatedTotals"]), case)
            scores[library] = (mean(row["meansNs"]), mean(b / n for b, n in zip(row["allocatedTotals"], row["operations"])))
        require(not remaining and len(groups) == 14, f"Incomplete matrix for {runtime}")
        decisions = []
        for key, scores in groups.items():
            best = [min(values) for values in zip(*scores.values())]
            winners = [[lib for lib, scoreset in scores.items() if scoreset[i] == best[i]] for i in (0, 1)]
            require(all("Zendiator" in group for group in winners), f"{runtime} {key}: {scores}")
            decisions.append({"case": key, "fastest": winners[0], "minimumBytes": winners[1]})
        runtimes[runtime] = decisions
    require(len(runtimes) == 2 and {r.removeprefix(".NET ").split(".")[0] for r in runtimes} == {"10", "11"}, "Expected both runtimes")
    return {"sha": sha, "runtimes": runtimes}


def main():
    parser = argparse.ArgumentParser(description="Check Zendiator 2.1 release measurements without running benchmarks.")
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("spec").add_argument("runtime")
    union = commands.add_parser("unions")
    union.add_argument("directory", type=Path)
    union.add_argument("runtime")
    peer = commands.add_parser("competition")
    peer.add_argument("report", type=Path)
    peer.add_argument("--sha", required=True)
    args = parser.parse_args()
    try:
        if args.command == "spec":
            result = spec(args.runtime)
        elif args.command == "unions":
            result = unions(args.directory, args.runtime)
        else:
            result = competition(args.report, args.sha)
        print(json.dumps(result, indent=2))
    except (KeyError, OSError, ValueError, TypeError, IndexError) as ex:
        sys.exit(f"Release check failed: {ex}")


if __name__ == "__main__":
    main()
