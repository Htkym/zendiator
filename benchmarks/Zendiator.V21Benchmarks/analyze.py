import argparse
import csv
import hashlib
import json
import math
from pathlib import Path
from statistics import median


TARGETS = {
    "hooks-3": (7.18, 0),
    "scope-hooks-3": (171.27, 496),
    "stream-5-sync": (5893, None),
    "stream-5-yield": (259200, None),
    "request-union-inline": (1.66, 0),
    "send-object-64": (7.14, 0),
    "http-metadata": (1.87, 0),
    "generator-edit-20": (300000, 36600),
    "pubsub-empty": (0.48, 0),
    "pubsub-16": (27.78, 0),
    "pubsub-16-after-removal": (40.68, 0),
    "pubsub-churn": (46.82, 0),
    "pubsub-key-string": (17.97, 0),
    "pubsub-key-int": (26.43, 0),
}
EXTRA = {"sink-5-sync", "sink-5-yield", "pubsub-empty-sync", "pubsub-churn-sync",
         "scope-only", "scope-send", "scope-handler", "scope-mediator"}
CASES = TARGETS.keys() | EXTRA
BASELINE = {case for case in CASES if not case.startswith("pubsub-")}


def require(condition, description):
    if not condition:
        raise ValueError(description)


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def builds(root, runtime):
    result = {}
    for name, build in read(root / "builds.json").items():
        require(not build["Dirty"], f"{name} has uncommitted changes")
        framework = "net10.0" if runtime == "10.0.16" else "net11.0"
        require(build.get("Framework", "net11.0") == framework, f"Unexpected target for {name}")
        hashes = {}
        for entry in build["Hashes"]:
            filename = entry["Path"].replace("\\", "/").split("/")[-1]
            binary = root / name / "bin/Zendiator.V21Benchmarks/release" / filename
            digest = hashlib.sha256(binary.read_bytes()).hexdigest()
            require(digest == entry["Hash"].lower(), f"Hash mismatch for {binary}")
            hashes[filename] = digest
        require("Zendiator.V21Benchmarks.dll" in hashes and "Zendiator.dll" in hashes, name)
        result[name] = {"commit": build["SourceCommit"], "sha256": hashes}
    require(result.keys() == {"baseline", "candidate"}, "Expected both builds")
    return result


def summarize(root):
    order = [["baseline", "candidate"] if i % 2 else ["candidate", "baseline"] for i in range(1, 9)]
    scopes = {"baseline": [], "candidate": []}
    results = {}
    environment = None
    with (root / "samples.csv").open(encoding="utf-8-sig", newline="") as source:
        rows = csv.DictReader(source)
        for pair, variants in enumerate(order, 1):
            for position, name in enumerate(variants, 1):
                path = root / f"{pair}-{name}.json"
                run = read(path)
                baseline = name == "baseline"
                platform = [run[key] for key in ("Runtime", "Architecture", "Affinity", "OS", "Frequency")]
                environment = environment or platform
                require(environment == platform and platform[0] in ("10.0.16", "11.0.0") and
                        platform[1:3] == ["X64", 15], path)
                require(not run["ValidateOnly"] and run["Version"] == ("2.0.0.0" if baseline else "2.1.0.0"), path)
                expected = BASELINE if baseline else CASES
                samples = run["Samples"]
                require(len(samples) == len(expected) and {s["Case"] for s in samples} == expected, path)
                require(len(run["Warmups"]) == 8 * len(samples), path)
                scopes[name].append(run["ScopeDistributions"])
                for sample in samples:
                    case = sample["Case"]
                    n, checksum = sample["Count"], sample["Checksum"]
                    ticks, size = sample["ElapsedTicks"], sample["TotalBytes"]
                    where = f"{path} {case}"
                    require(n > 0 and ticks > 0 and size >= 0, where)
                    row = next(rows, {})
                    require([row.get(k) for k in ("Pair", "Order", "Variant", "Case", "ValidateOnly")] ==
                            [str(pair), str(position), name, case, "False"], where)
                    require(all(int(row[k]) == sample[k] for k in ("Count", "Checksum", "ElapsedTicks", "TotalBytes")), where)
                    for key, value in (("MeanNs", ticks * 1e9 / platform[4] / n), ("BytesPerOp", size / n)):
                        require(math.isclose(value, sample[key]) and math.isclose(value, float(row[key])), where)
                    warmups = [x for x in run["Warmups"] if x["Case"] == case]
                    require(len(warmups) == 8 and all(x["Count"] == max(n, 512) and
                            x["Checksum"] * n == checksum * x["Count"] for x in warmups), where)
                    case_data = results.setdefault(case, {"count": n, "checksum": checksum})
                    require((n, checksum) == (case_data["count"], case_data["checksum"]), where)
                    case_data.setdefault(name, {"ticksBytes": []})["ticksBytes"].append([ticks, size])
        require(next(rows, None) is None, "Unexpected rows in samples.csv")

    runtime, architecture, affinity, os, frequency = environment
    for case, data in results.items():
        for name in ("baseline", "candidate") if case in BASELINE else ("candidate",):
            measurements = data[name]["ticksBytes"]
            durations = [t * 1e9 / frequency / data["count"] for t, _ in measurements]
            sizes = [b / data["count"] for _, b in measurements]
            data[name].update(medianNs=median(durations), medianBytes=median(sizes),
                              minNs=min(durations), maxNs=max(durations))
        if case in TARGETS:
            ns, limit = TARGETS[case]
            candidate = data["candidate"]
            data.update(targetNs=ns, targetBytes=limit, meetsTime=candidate["medianNs"] <= ns,
                        meetsAllocation=limit is None or candidate["medianBytes"] <= limit)
    return dict(runtime=runtime, os=os, architecture=architecture, affinity=affinity, timerFrequency=frequency,
                order=order, builds=builds(root, runtime), scopeDistributions=scopes, measurements=results)


def main():
    parser = argparse.ArgumentParser(description="Verify a complete 2.1 paired run and report the observed medians.")
    parser.add_argument("directory", type=Path)
    root = parser.parse_args().directory
    report = summarize(root)
    passed = 0
    for name in TARGETS:
        case = report["measurements"][name]
        ok = case["meetsTime"] and case["meetsAllocation"]
        passed += ok
        sample = case["candidate"]
        print(f"{name:26} {sample['medianNs']:12.3f} ns {sample['medianBytes']:10.2f} B  {'met' if ok else 'over'}")
    (root / "measurements.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8", newline="\n")
    print(f"{passed} of {len(TARGETS)} targets met.")


if __name__ == "__main__":
    main()
