"""Run one BDN case per process in a verified cross-library order."""

import argparse
import hashlib
import json
import math
import os
import re
import shutil
import signal
import statistics
import subprocess
import sys
import uuid
from pathlib import Path

from interleaved_plan import identity, make_plan, normalize_case, verify_log
from owned_process import OwnedCommand, process_alive, process_identity
from measurement_suites import SUITES, suite_name, project_for, consumer_name, gate_count
from artifact_gate import (PROTOCOL as ARTIFACT_GATE_PROTOCOL, ensure_artifact_gate, check_artifact_binding, child_snapshot, tree_hashes, within,
                           filesystem_path, ordinary_path, resolve_path, glob_paths, read, sha, write as write_json)


PROJECT = Path(__file__).resolve().parent
REPO = PROJECT.parent.parent
PROFILE = "Release; affinity 1; 20 warmup; 12 measurement; 500 ms requested iteration; 1 launch"
PAIRED_PROFILE = "Release; unpinned; 10 warmup; 12 measurement; 125 ms requested iteration; one precompiled host per suite"
PAIRED_ROUNDS = 6
DEFAULT_RUNTIME = "11.0.0"
RUNTIMES = {"10.0.14": ("net10.0", "10.0.404"), "10.0.16": ("net10.0", "11.0.100"),
            "11.0.0": ("net11.0", "11.0.100"), "11.0.1": ("net11.0", "11.0.101")}


def command(args, cwd=REPO):
    return subprocess.check_output(args, cwd=cwd, text=True).strip()


def source_digest():
    files = command(["git", "ls-files", "--", "src", "benchmarks"]).splitlines()
    digest = hashlib.sha256()
    for name in sorted(files):
        path = REPO / name
        digest.update(name.encode("utf-8"))
        digest.update(bytes.fromhex(sha(path)))
    return digest.hexdigest().upper()


def check_project_discovery(projects=(PROJECT,)):
    # BDN starts from each project and searches below the nearest solution.
    benchmark_root = PROJECT.parent
    if not (benchmark_root / "Zendiator.Benchmarks.slnx").is_file():
        raise ValueError("The benchmark solution is missing")
    for project in projects:
        expected = resolve_path(project / (consumer_name(project) + ".csproj"))
        matches = sorted(resolve_path(path) for extension in (".csproj", ".fsproj", ".vbproj")
                         for path in glob_paths(benchmark_root, "**/" + expected.with_suffix(extension).name))
        if matches != [expected]:
            found = ", ".join(str(path) for path in matches) or "none"
            raise ValueError("BDN requires exactly one selected benchmark project below the benchmark solution; "
                             f"found: {found}. Remove duplicate benchmark projects from that directory.")


def benchmark_output(project, framework):
    return project / "bin" / "Release" / framework


def build_paths(project, framework):
    targets = read(project / "obj/project.assets.json")["targets"][framework]
    product = next((entry for name, entry in targets.items()
                    if name.split("/", 1)[0].casefold() == "zendiator" and entry["type"] == "project"), None)
    product_version = product["framework"].removeprefix(".NETCoreApp,Version=v") if product else ""
    if not re.fullmatch(r"\d+\.\d+", product_version):
        raise ValueError(f"Could not resolve the Zendiator project target for {project} ({framework})")
    return {
        "runtimeSha256": REPO / "src/Zendiator/bin/Release" / ("net" + product_version) / "Zendiator.dll",
        "benchmarkSha256": benchmark_output(project, framework) / (consumer_name(project) + ".dll"),
        "generatorSha256": REPO / "src/Zendiator.SourceGenerator/bin/Release/netstandard2.0/Zendiator.SourceGenerator.dll",
    }


def check_binary_identity(session, framework):
    builds = session.get("builds", {"usecase": session})
    for suite, built in builds.items():
        project = project_for({"Project": suite})
        if any((sha(path) if filesystem_path(path).exists() else None) != built[key]
               for key, path in build_paths(project, framework).items()):
            raise ValueError("Built DLL identity changed")


def check_shared_binary_identity(projects, session, resume=False, framework=RUNTIMES[DEFAULT_RUNTIME][0]):
    copies = {}
    for suite, project in projects.items():
        root = resolve_path(benchmark_output(project, framework))
        if not filesystem_path(root).is_dir():
            raise ValueError(f"Missing selected project build output: {suite}: rootPath={root}")
        for path in glob_paths(root, "*"):
            if path.suffix.casefold() == ".dll" and filesystem_path(path).is_file():
                copies.setdefault(path.name.casefold(), {})[suite] = resolve_path(path)
    shared = {}
    for name, paths in sorted(copies.items()):
        if len(paths) < 2:
            continue
        shared[name] = {suite: {"rootPath": str(path), "sha256": sha(path)} for suite, path in paths.items()}
        if len({assembly["sha256"] for assembly in shared[name].values()}) != 1:
            details = "; ".join(f"{suite}: rootPath={assembly['rootPath']} sha256={assembly['sha256']}"
                                for suite, assembly in shared[name].items())
            raise ValueError(f"Shared DLL {name} differs across selected projects: {details}")
    if resume:
        previous = session.get("sharedDllPreflight")
        if not isinstance(previous, dict):
            raise ValueError("Missing shared DLL preflight identity; cannot resume")
        if previous != shared:
            changed = next(name for name in sorted(previous.keys() | shared.keys()) if previous.get(name) != shared.get(name))
            raise ValueError(f"Shared DLL preflight identity changed; cannot resume: {changed}; "
                             f"recorded={previous.get(changed)}; current={shared.get(changed)}")
    session["sharedDllPreflight"] = shared


def case_session(row, session, group):
    if "builds" not in session:
        return session
    suite = suite_name(row["Case"])
    return dict(session, **session["builds"][suite],
                gateSha256={group: session["gateSha256"][group + ":" + suite]})


def run_logged(args, path, env, cwd=PROJECT):
    filesystem_path(path.parent).mkdir(parents=True, exist_ok=True)
    marker = path.with_name(path.name + ".process.json")
    record = {"schemaVersion": 2, "pid": None, "command": args,
              "state": "preparing", "cleanupVerified": False}
    # Persist uncertainty before launching: a crash without ChildEvidence must block resume.
    write_json(marker, record)
    with filesystem_path(path).open("w", encoding="utf-8") as log:
        owned = OwnedCommand(args, cwd, env, log)
        old_term = signal.getsignal(signal.SIGTERM)

        def interrupted(*_):
            raise KeyboardInterrupt

        signal.signal(signal.SIGTERM, interrupted)
        try:
            owned.start()
            record.update(pid=owned.process.pid, processIdentity=process_identity(owned.process.pid),
                          containment=owned.kind, state="running")
            write_json(marker, record)
            owned.release()
            code = owned.process.wait()
            if not owned.wait_empty(2):
                raise RuntimeError("Command exited with live owned descendants")
            if code:
                raise RuntimeError(f"Command failed ({code}); retained log: {path}")
            record.update(state="exited", exitCode=code, cleanupVerified=True)
            write_json(marker, record)
        except BaseException as error:
            # A second interrupt must not skip cleanup or produce a verified marker.
            old_int = signal.signal(signal.SIGINT, signal.SIG_IGN)
            signal.signal(signal.SIGTERM, signal.SIG_IGN)
            try:
                try:
                    verified = owned.stop_and_wait()
                except Exception as cleanup_error:
                    verified = False
                    record["cleanupError"] = str(cleanup_error)
                record.update(state="interrupted" if isinstance(error, KeyboardInterrupt) else "failed",
                              exitCode=owned.process.returncode if owned.process else None,
                              cleanupVerified=verified)
                write_json(marker, record)
            finally:
                signal.signal(signal.SIGINT, old_int)
            raise
        finally:
            try:
                owned.close()
            finally:
                signal.signal(signal.SIGTERM, old_term)



def check_owned_markers(directory):
    for marker in glob_paths(directory, "**/*.process.json"):
        state = read(marker)
        if (state.get("schemaVersion") != 2 or state.get("cleanupVerified") is not True or
            state.get("state") not in ("exited", "interrupted", "failed")):
            raise RuntimeError(f"Owned process tree termination is unverified; do not resume: {marker}")


def check_abandoned(case_dir):
    for attempt in glob_paths(case_dir, "attempt-*"):
        if not list(glob_paths(attempt, "*.process.json")):
            raise RuntimeError(f"No process containment evidence; do not resume: {attempt}")
        check_owned_markers(attempt)
        for evidence in glob_paths(attempt, "child-*.json"):
            child = read(evidence)
            identity = child.get("processIdentity")
            if not isinstance(identity, dict) or identity.get("pid") != child["pid"]:
                raise RuntimeError(f"Missing or inconsistent child process identity; do not resume: {evidence}")
            if process_alive(identity):
                raise RuntimeError(f"Prior BDN child {child['pid']} is still running: {evidence}")


def check_resume_ownership(output):
    # Include restore/build/gate and completed cases, not just an unfinished BDN case.
    if filesystem_path(output / "builds").exists():
        suites = read(output / "session.json").get("builds", {})
        if not suites or any(suite not in SUITES for suite in suites):
            raise RuntimeError("Missing selected project build identities; do not resume")
        roots = [output / "builds" / suite for suite in suites]
    else:
        roots = [output]
    for root in roots:
        for name in ("restore.log.process.json", "build.log.process.json"):
            if not filesystem_path(root / name).exists():
                raise RuntimeError(f"Missing build containment evidence; do not resume: {root / name}")
    check_owned_markers(output)
    for cases in glob_paths(output, "runs/*/cases"):
        for case_dir in filesystem_path(cases).iterdir():
            if case_dir.is_dir():
                check_abandoned(ordinary_path(case_dir))


def clean_env(*excluded):
    names = {name.casefold() for name in (
        "COLD_RUN", "COLD_EVIDENCE_DIR", "COLD_AUDIT_REG", "COLD_CAPTURE_CHILD", "COLD_EXPECT_Z_SHA",
        "COLD_MATRIX_FILE", "COLD_PINNED", "COLD_EXPECT_CHILD_Z_SHA",
        "COLD_SKIP_GATE", "COLD_GATE_PROOF", "COLD_SINGLE_CASE", "ZendiatorBenchmarkRuntime", "ZendiatorBenchmarkAffinity", *excluded)}
    return {name: value for name, value in os.environ.items() if name.casefold() not in names}


def measurement_env(runtime):
    settings = dict(MSBUILDDISABLENODEREUSE="1", DOTNET_CLI_USE_MSBUILD_SERVER="0", UseSharedCompilation="false",
                    ZendiatorFormalMeasurement="true", ZendiatorBenchmarkRuntime=runtime, DOTNET_ROLL_FORWARD="Disable")
    return clean_env("RuntimeFrameworkVersion", *settings) | settings


def gate_valid(path, expected=389):
    if not filesystem_path(path).exists():
        return False
    records = read(path)
    return len(records) == expected and all(row.get("status") == "Passed" for row in records)


def check_runtime(evidence, expected, path):
    if evidence.get("runtime") != expected:
        raise ValueError(f"Expected runtime {expected}, found {evidence.get('runtime')}: {path}")


def check_case(row, attempt, session, require_artifact_gate=True):
    project = PROJECT if suite_name(row["Case"]) == "usecase" else project_for(row["Case"])
    session = case_session(row, session, attempt.parents[2].name)
    outcome = read(attempt / "outcome.json")
    if any(outcome.get(key) != value for key, value in (("cases", 1), ("failures", 0), ("validationErrors", 0))):
        raise ValueError(f"Incomplete BDN result: {attempt}")
    verify_log([row], attempt / "run.log")
    if row["Case"]["Method"] in ("FirstSend", "ColdOuterFailure"):
        check_firstsend(attempt / "run.log", [row["Case"]])
    children = list(glob_paths(attempt, "child-*.json"))
    reports = list(glob_paths(attempt / "results", "*-full.json"))
    if len(children) != 1 or len(reports) != 1:
        raise ValueError(f"Expected one child and one report: {attempt}")
    data = read(reports[0])
    if len(data["Benchmarks"]) != 1:
        raise ValueError(f"Expected one benchmark result: {reports[0]}")
    result = data["Benchmarks"][0]
    result_case = {"Type": result["Type"], "Method": result["Method"]}
    if "Project" in row["Case"]:
        result_case["Project"] = row["Case"]["Project"]
    for item in re.split(r"[,\&]\s*", result.get("Parameters") or ""):
        if "=" not in item:
            continue
        name, value = item.split("=", 1)
        if name == "Count":
            result_case[name] = int(value)
        elif name == "Asynchronous":
            result_case[name] = value == "True"
        elif name == "Lifetime":
            result_case[name] = value
    if identity(result_case) != identity(row["Case"]):
        raise ValueError(f"BDN JSON differs from selected case: {reports[0]}")
    child = read(children[0])
    check_runtime(child, session["runtime"], children[0])
    assemblies = {assembly["name"]: assembly["sha256"] for assembly in child["assemblies"]}
    if len(assemblies) != len(child["assemblies"]) or any(not digest for digest in assemblies.values()):
        raise ValueError(f"Duplicate assembly names or missing child SHA: {children[0]}")
    hashes = [assemblies.get("Zendiator")]
    if len(hashes) != 1 or not hashes[0]:
        raise ValueError(f"Missing child product SHA: {children[0]}")
    manifest = read(attempt / "manifest.json")
    check_runtime(manifest, session["runtime"], attempt / "manifest.json")
    if (manifest["runtimeSha256"] != session["runtimeSha256"] or
        manifest["assemblySha256"] != session["benchmarkSha256"] or
        manifest["generatorSha256"] != session["generatorSha256"] or
        manifest["gateProofSha256"] != session["gateSha256"][attempt.parents[2].name] or
        manifest["diSha256"] != session["diSha256"]):
        raise ValueError(f"Product, benchmark, generator, DI, or gate identity changed: {attempt}")
    record = {"attempt": attempt.name, "case": row["Case"], "childSha256": hashes[0],
              "childAssemblies": assemblies, "reportSha256": sha(reports[0]),
              "childEvidenceSha256": sha(children[0])}
    if require_artifact_gate:
        record["artifactGate"] = check_artifact_binding(row, attempt, session, project)
    return record


def prepare_paired_host(project, framework, cases, directory, runtime, saved):
    bundle = directory / "bundle"
    if saved:
        if (tree_hashes(bundle) != saved["hashes"] or sha(directory / "host.json") != saved["hostSha256"]
                or sha(directory / "program.notcs") != saved["sourceSha256"]):
            raise ValueError(f"Paired host changed after build: {directory}")
        return saved
    matrix = directory / "matrix.json"
    write_json(matrix, cases)
    entry = benchmark_output(project, framework) / (consumer_name(project) + ".dll")
    run_logged(["dotnet", str(entry), "--prepare-paired", str(matrix), str(directory)],
               directory / "compile.log", measurement_env(runtime), cwd=project)
    host = read(directory / "host.json")
    executable = resolve_path(host["executable"])
    if not within(executable, entry.parent) or not within(host["source"], entry.parent):
        raise ValueError(f"BenchmarkDotNet generated a host outside the project: {executable}")
    for index, (case, spec) in enumerate(zip(cases, host["cases"], strict=True)):
        expected = {"Type": spec["type"], "Method": spec["method"], **spec["parameters"]}
        if spec["id"] != index or expected != {k: v for k, v in case.items() if k != "Project"}:
            raise ValueError(f"Generated benchmark differs from selected case: {case}")
    shutil.copytree(filesystem_path(executable.parent), filesystem_path(bundle))
    shutil.copyfile(filesystem_path(host["source"]), filesystem_path(directory / "program.notcs"))
    return {"bundle": str(bundle), "program": executable.name, "cases": host["cases"],
            "sourceSha256": sha(directory / "program.notcs"), "hostSha256": sha(directory / "host.json"),
            "hashes": tree_hashes(bundle)}


def paired_command(row, session):
    case = row["Case"]
    host = session["pairedHosts"][suite_name(case)]
    spec, = [item for item in host["cases"] if item["type"] == case["Type"] and item["method"] == case["Method"]
             and item["parameters"] == {k: v for k, v in case.items() if k not in ("Type", "Method", "Project")}]
    return ["dotnet", str(Path(host["bundle"]) / host["program"]),
            "--benchmarkName", spec["display"], "--job", "Paired", "--benchmarkId", str(spec["id"])]


def paired_metrics(log, method):
    text = filesystem_path(log).read_text(encoding="utf-8")
    jobs = re.findall(r"^// Job: Paired\((.+)\)$", text, re.M)
    expected = ("Server=False", "IterationCount=12", "IterationTime=125ms", "LaunchCount=1", "WarmupCount=10")
    if len(jobs) != 1 or not all(flag in jobs[0].split(", ") for flag in expected) or not text.strip().endswith("// AfterAll"):
        raise ValueError(f"Incomplete or incorrect paired job: {log}")
    counts = {}
    results = []
    for stage, index, count, total in re.findall(r"^Workload(Warmup|Actual|Result)\s+(\d+): (\d+) op, ([\d.]+) ns,", text, re.M):
        counts.setdefault(stage, []).append(int(count))
        if int(index) != len(counts[stage]) or int(count) == 0:
            raise ValueError(f"Invalid workload iteration: {log}")
        if stage == "Result":
            results.append(float(total) / int(count))
    if len(counts.get("Warmup", [])) != 10 or len(counts.get("Actual", [])) != 12 or not 1 <= len(results) <= 12:
        raise ValueError(f"Incomplete workload observations: {log}")
    memory, = re.findall(r"^// GC:\s+\d+ \d+ \d+ (\d+) (\d+)$", text, re.M)
    operations = int(memory[1])
    if any(count != operations for values in counts.values() for count in values):
        raise ValueError(f"Timing and GC operations differ: {log}")
    if method in ("FirstSend", "ColdOuterFailure") and (operations != 16384 or "UnrollFactor=1" not in jobs[0]):
        raise ValueError(f"Fresh scope workload size differs: {log}")
    mean = statistics.fmean(results)
    if not math.isfinite(mean) or mean <= 0:
        raise ValueError(f"Invalid timing: {log}")
    return {"meanNs": mean, "allocatedBytes": int(memory[0]) / operations, "operations": operations,
            "allocatedTotal": int(memory[0]), "resultsNs": results}


def paired_observation(row, attempt, session):
    case = row["Case"]
    host = session["pairedHosts"][suite_name(case)]
    final, snapshot, loaded = child_snapshot(row, attempt, session["runtime"])
    if final.get("processorAffinity") != session.get("processorAffinity"):
        raise ValueError(f"Unexpected benchmark processor affinity: {attempt}")
    command = read(attempt / "run.log.process.json")
    line, = [line for line in filesystem_path(attempt / "run.log").read_text(encoding="utf-8").splitlines()
             if line.startswith("Measured process ")]
    measured = json.loads(line.removeprefix("Measured process "))
    if (command["command"] != paired_command(row, session) or command["processIdentity"] != measured["launcher"]
            or final["processIdentity"] != measured["child"] or command["exitCode"] != 0 or command["state"] != "exited" or command["cleanupVerified"] is not True):
        raise ValueError(f"Paired process differs from the planned case: {attempt}")
    if Path(host["program"]).stem not in loaded:
        raise ValueError(f"Missing generated BenchmarkDotNet host: {attempt}")
    for assembly in loaded.values():
        path = Path(assembly["path"])
        if within(path, final["runtimeEvidence"]["frameworkDirectory"]):
            continue
        if not within(path, host["bundle"]) or host["hashes"].get(path.name) != assembly["sha256"]:
            raise ValueError(f"Measured assembly differs from the validated bundle: {path}")
    return dict(case=case, attempt=attempt.name, finalSnapshotSha256=sha(snapshot), logSha256=sha(attempt / "run.log"),
                **paired_metrics(attempt / "run.log", case["Method"]))


def paired_summary(run, plan, session):
    groups = {}
    for ordinal, row in enumerate(plan, 1):
        record = completed(row, run / "cases" / f"{ordinal:04d}", session, paired=True)
        if not record:
            raise ValueError(f"Missing paired observation {ordinal}")
        groups.setdefault(identity(row["Case"]), (row, []))[1].append(record)
    results = []
    for row, records in groups.values():
        if len(records) != PAIRED_ROUNDS:
            raise ValueError(f"Missing paired rounds: {row}")
        times = [record["meanNs"] for record in records]
        allocations = [record["allocatedBytes"] for record in records]
        results.append(dict(row, meansNs=times, meanNs=statistics.fmean(times), medianNs=statistics.median(times),
                            minNs=min(times), maxNs=max(times), allocations=allocations,
                            meanBytes=statistics.fmean(allocations), medianBytes=statistics.median(allocations)))
    return results


def completed(row, case_dir, session, paired=False):
    marker = case_dir / "complete.json"
    if not filesystem_path(marker).exists():
        return None
    saved = read(marker)
    if identity(saved["case"]) != identity(row["Case"]):
        raise ValueError(f"Completed case differs from plan: {case_dir}")
    checked = (paired_observation if paired else check_case)(row, case_dir / saved["attempt"], session)
    if saved != checked:
        raise ValueError(f"Completed evidence changed: {case_dir}")
    return saved


def check_firstsend(log, expected):
    seen = {}
    label = None
    for line in filesystem_path(log).read_text(encoding="utf-8").splitlines():
        if line.startswith("// Benchmark: "):
            match = re.match(r"// Benchmark: (\S+\.(?:FirstSend|ColdOuterFailure)): .*?(?:\[Lifetime=([^]]+)\])?$", line)
            label = f"{match.group(1)}|{match.group(2) or ''}" if match else None
            if label:
                if "InvocationCount=16384" not in line or "UnrollFactor=1" not in line:
                    raise ValueError(f"FirstSend job changed: {line}")
                seen[label] = []
        elif label and line.startswith("WorkloadActual"):
            match = re.match(r"WorkloadActual\s+\d+: (\d+) op,", line)
            if match:
                seen[label].append(int(match.group(1)))
    wanted = {f'{case["Type"]}.{case["Method"]}|{case.get("Lifetime", "")}' for case in expected if case["Method"] in ("FirstSend", "ColdOuterFailure")}
    if set(seen) != wanted or any(len(values) != 12 or set(values) != {16384} for values in seen.values()):
        raise ValueError("FirstSend actual-operation evidence is incomplete")
    return {"passed": True, "cases": len(seen), "actualRows": sum(map(len, seen.values())),
            "operationsPerActualRow": 16384}


def finish_group(run, plan, cases, session):
    expected_names = {f"{i:04d}-full.json" for i in range(1, len(plan) + 1)}
    result_dir = run / "results"
    filesystem_path(result_dir).mkdir(exist_ok=True)
    if {path.name for path in glob_paths(result_dir, "*-full.json")} - expected_names:
        raise ValueError(f"Unexpected aggregate reports in {result_dir}")
    logs = []
    hashes = set()
    assembly_hashes = {}
    artifact_proofs = []
    for ordinal, row in enumerate(plan, 1):
        record = completed(row, run / "cases" / f"{ordinal:04d}", session)
        if record is None:
            raise ValueError(f"Missing completed case {ordinal}")
        attempt = run / "cases" / f"{ordinal:04d}" / record["attempt"]
        report = next(glob_paths(attempt / "results", "*-full.json"))
        child = next(glob_paths(attempt, "child-*.json"))
        shutil.copyfile(filesystem_path(report), filesystem_path(result_dir / f"{ordinal:04d}-full.json"))
        shutil.copyfile(filesystem_path(child), filesystem_path(run / f"child-{ordinal:04d}.json"))
        logs.append(filesystem_path(attempt / "run.log").read_text(encoding="utf-8"))
        hashes.add(record["childSha256"])
        artifact_proofs.append(record["artifactGate"])
        for name, digest in record["childAssemblies"].items():
            if any(name.startswith(directory + "-") for directory, _ in SUITES.values()):
                continue  # BDN generates a distinct executable for each selected case.
            if name in assembly_hashes and assembly_hashes[name] != digest:
                raise ValueError(f"Child assembly {name} changed within group")
            assembly_hashes[name] = digest
    if len(hashes) != 1:
        raise ValueError(f"Child product DLL differs across cases: {hashes}")
    log = run / "run.log"
    filesystem_path(log).write_text("\n".join(logs), encoding="utf-8")
    verify_log(plan, log)
    firstsend = check_firstsend(log, cases) if any(case["Method"] in ("FirstSend", "ColdOuterFailure") for case in cases) else None
    write_json(run / "run-info.json", {"group": run.name, "revision": session["revision"],
               "sdk": session["sdk"], "expectedCases": len(plan), "childCount": len(plan),
               "productHashes": sorted(hashes), "sourceDigest": session["sourceDigest"],
               "childAssemblyHashes": assembly_hashes, "runtime": session["runtime"],
               "executionOrder": "cross-library-interleaved-verified", "firstSendActual": firstsend,
               "artifactGateProtocol": session["artifactGateProtocol"], "artifactGateProofs": artifact_proofs,
               "profile": session.get("profile", PROFILE)})
    write_json(run / "outcome.json", {"cases": len(plan), "failures": 0, "validationErrors": 0})
    return next(iter(hashes))


def parse_args(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--group", choices=("custom",), default="custom")
    parser.add_argument("--matrix", type=Path, default=PROJECT.parent / "representative.json", help="Comparison matrix (defaults to the 14 representative cases)")
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--dry-run", action="store_true")
    parser.add_argument("--paired", action="store_true", help="Use six alternating rounds of precompiled BenchmarkDotNet cases in fresh processes")
    parser.add_argument("--affinity", type=lambda value: int(value, 0), help="Processor mask for paired workloads, for example 0xF")
    parser.add_argument("--reverse", action="store_true", help="Run the complete case plan in reverse order")
    parser.add_argument("--resume", action="store_true")
    parser.add_argument("--max-cases", type=int, help="Stop after this many completed cases; leave a resumable partial run")
    parser.add_argument("--runtime", choices=RUNTIMES, default=DEFAULT_RUNTIME, help="Exact .NET runtime (default: %(default)s)")
    parser.add_argument("--expect-sdk", help="Exact SDK version (defaults to the version pinned for the selected runtime)")
    args = parser.parse_args(argv)
    if args.affinity is not None and (not args.paired or not 0 < args.affinity < 2 ** 63):
        parser.error("--affinity requires --paired and a positive 63-bit mask")
    if args.expect_sdk is None:
        args.expect_sdk = RUNTIMES[args.runtime][1]
    return args


def main():
    args = parse_args()
    framework = RUNTIMES[args.runtime][0]
    group = args.group
    matrix = resolve_path(args.matrix)
    cases = [normalize_case(case) for case in read(matrix)]
    plan, keys = make_plan(cases)
    if args.reverse:
        plan.reverse()
    if args.paired:
        plan = (plan + plan[::-1]) * (PAIRED_ROUNDS // 2)
    print(f"{group}: {len(plan)} cases, {keys} comparison keys; first: {plan[0]['Library']}")
    if args.dry_run:
        return
    selected_suites = sorted({suite_name(case) for case in cases},
                            key=lambda name: list(SUITES).index(name))
    selected_projects = {name: project_for({"Project": name}) for name in selected_suites}
    check_project_discovery(selected_projects.values())
    if args.max_cases is not None and args.max_cases < 1:
        raise ValueError("--max-cases must be positive")
    if command(["git", "status", "--porcelain=v1", "-uall"]):
        raise ValueError("Commit or remove workspace changes before formal measurement")
    sdk = command(["dotnet", "--version"])
    if sdk != args.expect_sdk:
        raise ValueError(f"SDK {sdk} differs from requested {args.expect_sdk}")
    output = resolve_path(args.output)
    if output == REPO or REPO in output.parents:
        raise ValueError("The retained child-artifact protocol requires output outside the source worktree")
    if args.resume:
        if not filesystem_path(output / "session.json").exists():
            raise ValueError("No session to resume")
        check_resume_ownership(output)
    elif filesystem_path(output).exists():
        raise ValueError(f"Output already exists: {output}")
    else:
        filesystem_path(output).mkdir(parents=True)
    current = {"revision": command(["git", "rev-parse", "HEAD"]), "sdk": sdk, "runtime": ".NET " + args.runtime,
               "sourceDigest": source_digest(), "groups": [group],
               "matrixSha256": {group: sha(matrix)},
               "profile": PAIRED_PROFILE if args.paired else PROFILE, "reverse": args.reverse,
               "artifactGateProtocol": "paired-prebuilt-v1" if args.paired else ARTIFACT_GATE_PROTOCOL,
               "entryProtocol": "zendiator-shared-measurement-v2", "suites": selected_suites}
    if args.affinity is not None:
        current["processorAffinity"] = args.affinity
        current["profile"] = PAIRED_PROFILE.replace("unpinned", f"affinity {args.affinity:#x}")
    if args.resume:
        session = read(output / "session.json")
        if not session.get("sessionId"):
            raise ValueError("No session identity for exact-child artifact proofs; cannot resume")
        if any(session.get(key) != value for key, value in current.items()):
            raise ValueError("Revision, SDK, runtime, source, group, or matrix changed; cannot resume")
    else:
        session = dict(current)
        session["sessionId"] = uuid.uuid4().hex
        session["builds"] = {}
        build_flags = ["--disable-build-servers", "-p:UseSharedCompilation=false",
                       "-p:ZendiatorFormalMeasurement=true", "-nodeReuse:false"]
        for suite, project in selected_projects.items():
            project_file = project / (consumer_name(project) + ".csproj")
            build_output = output / "builds" / suite
            env = measurement_env(args.runtime)
            run_logged(["dotnet", "restore", str(project_file), "--locked-mode", *build_flags],
                       build_output / "restore.log", env, cwd=project)
            run_logged(["dotnet", "build", str(project_file), "-c", "Release", "--no-restore", *build_flags],
                       build_output / "build.log", env, cwd=project)
            session["builds"][suite] = {
                key: sha(path) if key != "generatorSha256" or filesystem_path(path).exists() else None
                for key, path in build_paths(project, framework).items()}
        write_json(output / "session.json", session)
    check_binary_identity(session, framework)
    check_shared_binary_identity(selected_projects, session, args.resume, framework)
    write_json(output / "session.json", session)

    completed_count = 0
    run = output / "runs" / group
    filesystem_path(run).mkdir(parents=True, exist_ok=True)
    plan_file = run / "execution-plan.json"
    if filesystem_path(plan_file).exists():
        if read(plan_file) != plan:
            raise ValueError(f"Plan changed: {run}")
    else:
        write_json(plan_file, plan)
    proofs = {}
    for suite in selected_suites:
        project = selected_projects[suite]
        gate_output = run / "gates" / suite
        proof = gate_output / "correctness.json"
        expected = gate_count(project)
        built = session["builds"][suite]
        dll = benchmark_output(project, framework) / (consumer_name(project) + ".dll")
        if args.paired:
            hosts = session.setdefault("pairedHosts", {})
            host = prepare_paired_host(project, framework, [c for c in cases if suite_name(c) == suite],
                                       output / "builds" / suite, args.runtime, hosts.get(suite))
            hosts[suite] = host
            write_json(output / "session.json", session)
            dll = Path(host["bundle"]) / dll.name
            built = dict(built, runtimeSha256=host["hashes"]["Zendiator.dll"], benchmarkSha256=host["hashes"][dll.name])
            if suite == "usecase" and not gate_valid(gate_output / "struct-upstream-correctness.json", 96):
                run_logged(["dotnet", str(dll), "--validate-struct-upstream", str(gate_output)],
                           gate_output / "parity.log", measurement_env(args.runtime), cwd=project)
                if not gate_valid(gate_output / "struct-upstream-correctness.json", 96):
                    raise ValueError(f"Stream cursor parity failed: {gate_output}")
        if not gate_valid(proof, expected):
            if filesystem_path(proof).exists():
                raise ValueError(f"Existing gate evidence is invalid: {proof}")
            env = measurement_env(args.runtime)
            env.update(COLD_RUN=str(gate_output), COLD_PINNED="1", COLD_EXPECT_CHILD_Z_SHA="SKIP")
            run_logged(["dotnet", str(dll), "--validate-only"], gate_output / "gate.log", env, cwd=project)
            if not gate_valid(proof, expected):
                raise ValueError(f"Correctness gate failed: {gate_output}")
        if args.paired and suite != "usecase":
            verified = {(item["type"].split(".")[-1], item["method"], tuple(sorted(item.get("parameters", {}).items())))
                        for item in read(proof)}
            for spec in host["cases"]:
                if (spec["type"], spec["method"], tuple(sorted(spec["parameters"].items()))) not in verified:
                    raise ValueError(f"Missing correctness evidence for {spec['display']}")
        gate_manifest = read(gate_output / "manifest.json")
        if (gate_manifest["runtimeSha256"] != built["runtimeSha256"] or
            gate_manifest["assemblySha256"] != built["benchmarkSha256"] or
            gate_manifest["generatorSha256"] != built["generatorSha256"]):
            raise ValueError(f"Gate DLL identity differs from built DLL: {gate_output}")
        check_runtime(gate_manifest, session["runtime"], gate_output / "manifest.json")
        if session.get("diSha256", gate_manifest["diSha256"]) != gate_manifest["diSha256"]:
            raise ValueError("Gate diSha256 changed during measurement")
        session["diSha256"] = gate_manifest["diSha256"]
        session.setdefault("gateSha256", {})
        gate_key = group + ":" + suite
        proof_sha = sha(proof)
        if gate_key in session["gateSha256"] and session["gateSha256"][gate_key] != proof_sha:
            raise ValueError(f"Gate evidence changed: {proof}")
        session["gateSha256"][gate_key] = proof_sha
        proofs[suite] = proof
    if args.paired:
        shared = {}
        for host in session["pairedHosts"].values():
            for name, digest in host["hashes"].items():
                if name.endswith(".dll") and shared.setdefault(name, digest) != digest:
                    raise ValueError(f"Precompiled {name} differs between measured suites")
    write_json(output / "session.json", session)
    for ordinal, row in enumerate(plan, 1):
        case_dir = run / "cases" / f"{ordinal:04d}"
        if completed(row, case_dir, session, paired=args.paired):
            completed_count += 1
            continue
        if args.max_cases is not None and completed_count >= args.max_cases:
            print(f"Stopped after {completed_count} completed cases; resume with --resume")
            return
        if (source_digest() != session["sourceDigest"] or
            command(["git", "rev-parse", "HEAD"]) != session["revision"] or
            command(["dotnet", "--version"]) != session["sdk"]):
            raise ValueError("Source or SDK changed during measurement")
        check_binary_identity(session, framework)
        check_abandoned(case_dir)
        filesystem_path(case_dir).mkdir(parents=True, exist_ok=True)
        attempt = case_dir / f"attempt-{len(list(glob_paths(case_dir, 'attempt-*'))) + 1:04d}"
        filesystem_path(attempt).mkdir()
        one_case = attempt / "matrix.json"
        write_json(one_case, [row["Case"]])
        suite = suite_name(row["Case"])
        project = selected_projects[suite]
        env = measurement_env(args.runtime)
        if args.paired:
            if args.affinity is not None:
                env["ZendiatorBenchmarkAffinity"] = str(args.affinity)
            env.update(COLD_EVIDENCE_DIR=str(attempt), COLD_CAPTURE_CHILD="1",
                       COLD_EXPECT_Z_SHA=session["pairedHosts"][suite]["hashes"]["Zendiator.dll"])
            run_logged(paired_command(row, session), attempt / "run.log", env, cwd=project)
            record = paired_observation(row, attempt, session)
        else:
            env.update(COLD_RUN=str(attempt), COLD_MATRIX_FILE=str(one_case), COLD_PINNED="1",
                       COLD_SKIP_GATE="1", COLD_SINGLE_CASE="1", COLD_GATE_PROOF=str(proofs[suite]), COLD_EXPECT_CHILD_Z_SHA="SKIP")
            dll = benchmark_output(project, framework) / (consumer_name(project) + ".dll")
            benchmark_args = ["dotnet", str(dll), "--filter", "*"]
            run_logged(benchmark_args, attempt / "run.log", env, cwd=project)
            check_case(row, attempt, session, require_artifact_gate=False)
            ensure_artifact_gate(row, attempt, session, project, run_logged, clean_env)
            record = check_case(row, attempt, session)
        write_json(case_dir / "complete.json", record)
        completed_count += 1
        print(f"{group} {ordinal}/{len(plan)}: {row['Library']} {row['Case']['Type']}.{row['Case']['Method']}", flush=True)
    if source_digest() != session["sourceDigest"] or command(["git", "rev-parse", "HEAD"]) != session["revision"]:
        raise ValueError("Source changed during measurement")
    if args.paired:
        write_json(output / "paired.json", paired_summary(run, plan, session))
        print(f"Verified paired run: {output}")
        return
    finish_group(run, plan, cases, session)
    analysis = [sys.executable, str(PROJECT / "analyze.py"), str(output), "--matrix", str(matrix)]
    run_logged(analysis, output / "analyze.log", clean_env())
    print(f"Verified interleaved run: {output}")


if __name__ == "__main__":
    main()
