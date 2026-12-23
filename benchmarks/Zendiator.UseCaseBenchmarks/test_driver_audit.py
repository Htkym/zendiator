"""Synthetic artifacts only; real process fixtures require explicit opt-in.

Run process fixtures only in an authorized slot with
ZENDIATOR_DRIVER_PROCESS_FIXTURES=1. They launch Python sleepers, never dotnet.
"""

import csv
import json
import os
import signal
import subprocess
import sys
import tempfile
import time
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import Mock, patch

import run_interleaved as driver
import owned_process
from interleaved_plan import identity, library, make_plan, normalize_case, verify_log


class RuntimeSelectionContracts(unittest.TestCase):
    def test_runtime_selects_pinned_sdk_and_roll_forward_environment(self):
        for flags, runtime, sdk in (
                ([], "11.0.0", "11.0.100"),
                (["--runtime", "10.0.14"], "10.0.14", "10.0.404"),
                (["--runtime", "10.0.16"], "10.0.16", "11.0.100"),
                (["--runtime", "11.0.0"], "11.0.0", "11.0.100"),
                (["--runtime", "11.0.1"], "11.0.1", "11.0.101"),
                (["--runtime", "11.0.0", "--expect-sdk", "11.0.101"], "11.0.0", "11.0.101")):
            with self.subTest(flags=flags), patch.dict(os.environ, RUNTIMEFRAMEWORKVERSION="10.0.15",
                                                       ZENDIATORBENCHMARKRUNTIME="10.0.15",
                                                       DOTNET_ROLL_FORWARD="LatestMajor"):
                args = driver.parse_args(["--output", "unused", *flags])
                env = driver.measurement_env(args.runtime)
                self.assertEqual((args.runtime, args.expect_sdk), (runtime, sdk))
                self.assertEqual(env["ZendiatorBenchmarkRuntime"], runtime)
                self.assertEqual(env["DOTNET_ROLL_FORWARD"], "Disable")
                self.assertNotIn("runtimeframeworkversion", {name.casefold() for name in env})
                self.assertEqual([name for name in env if name.casefold() == "zendiatorbenchmarkruntime"],
                                 ["ZendiatorBenchmarkRuntime"])

    def test_processor_selection_is_explicit_per_paired_run(self):
        with patch.dict(os.environ, ZendiatorBenchmarkAffinity="3"):
            self.assertNotIn("ZendiatorBenchmarkAffinity", driver.measurement_env("11.0.1"))
        flags = ["--output", "unused", "--affinity", "0xf"]
        self.assertEqual(15, driver.parse_args([*flags, "--paired"]).affinity)
        with patch("sys.stderr"), self.assertRaises(SystemExit):
            driver.parse_args(flags)

    def test_net11_suite_binds_the_product_target_resolved_by_restore(self):
        with tempfile.TemporaryDirectory() as directory:
            repo = Path(directory)
            project = repo / "benchmarks" / driver.PROJECT.name
            assets = project / "obj/project.assets.json"
            assets.parent.mkdir(parents=True)
            for version in ("10.0", "11.0"):
                with self.subTest(product=version), patch.object(driver, "REPO", repo):
                    driver.write_json(assets, {"targets": {"net11.0": {"Zendiator/1.0.1": {
                        "type": "project", "framework": f".NETCoreApp,Version=v{version}"}}}})
                    paths = driver.build_paths(project, "net11.0")
                    self.assertEqual(paths["runtimeSha256"], repo / f"src/Zendiator/bin/Release/net{version}/Zendiator.dll")
                    self.assertEqual(paths["benchmarkSha256"].parent, project / "bin/Release/net11.0")


class PairedRunContracts(unittest.TestCase):
    def test_measurements_exclude_warmup_and_require_matching_operation_counts(self):
        lines = ["// Job: Paired(Server=False, IterationCount=12, IterationTime=125ms, LaunchCount=1, WarmupCount=10)"]
        for stage, count, total in (("Warmup", 10, 800), ("Actual", 12, 220), ("Result", 11, 140)):
            lines.extend(f"Workload{stage} {i}: 10 op, {total}.00 ns, {total/10} ns/op" for i in range(1, count + 1))
        lines.extend(["// GC:  0 0 0 160 10", "// AfterAll"])
        with tempfile.TemporaryDirectory() as directory:
            log = Path(directory) / "run.log"
            log.write_text("\n".join(lines))
            row = driver.paired_metrics(log, "Typed")
            self.assertEqual((row["meanNs"], row["allocatedBytes"]), (14, 16))
            with self.assertRaisesRegex(ValueError, "Fresh scope"):
                driver.paired_metrics(log, "FirstSend")
            for edit in (lines[1:], lines[:-1], lines[:11] + lines[12:], [*lines[:-2], "// GC:  0 0 0 160 11", lines[-1]]):
                log.write_text("\n".join(edit))
                with self.assertRaises(ValueError):
                    driver.paired_metrics(log, "Typed")


class ProjectPlanContracts(unittest.TestCase):
    def representative_cases(self):
        return driver.read(driver.PROJECT.parent / "representative.json")

    def test_representative_cases_retain_every_library_and_rotate_order(self):
        cases = self.representative_cases()
        plan, keys = make_plan(cases)
        self.assertEqual((len(plan), keys), (83, 14))
        self.assertEqual({identity(row["Case"]) for row in plan}, {identity(case) for case in cases})
        groups = {}
        for row in plan:
            groups.setdefault(tuple(row["ComparisonKey"]), []).append(row["Library"])
        self.assertEqual(groups[("Send0", "Typed", "Scoped", None, None)],
                         ["Zendiator", "MediatRHistorical", "Mediator", "DispatchR", "Immediate", "Foundatio"])
        self.assertEqual(groups[("Send5", "Typed", "Scoped", None, None)],
                         ["MediatRHistorical", "Mediator", "DispatchR", "Immediate", "Foundatio", "Zendiator"])

    def test_project_discovery_matches_the_benchmark_solution_boundary(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            benchmarks = root / "benchmarks"
            project = benchmarks / "Zendiator.UseCaseBenchmarks"
            project.mkdir(parents=True)
            name = project.name + ".csproj"
            (project / name).touch()
            (benchmarks / "Zendiator.Benchmarks.slnx").touch()
            archive = root / ".local"
            archive.mkdir()
            (archive / name).touch()
            with patch.object(driver, "PROJECT", project):
                driver.check_project_discovery([project])
                (benchmarks / name).with_suffix(".fsproj").touch()
                with self.assertRaisesRegex(ValueError, "exactly one"):
                    driver.check_project_discovery([project])

    def test_project_canonicalization_rejects_wrong_projects_and_false_hook_prefixes(self):
        case = {"Type": "ZendiatorSend0", "Method": "Typed", "Lifetime": "Scoped"}
        self.assertEqual(identity(case), identity(dict(case, Project="usecase")))
        self.assertEqual(normalize_case(case), normalize_case(dict(case, Project=None)))
        with self.assertRaisesRegex(ValueError, "duplicate cases"):
            make_plan([case, dict(case, Project="usecase")])
        for invalid in (dict(case, Project="hooks"), dict(case, Project="unknown"),
                        {"Type": "HZendiatorBenchmarks", "Method": "WarmSend"},
                        {"Type": "FoundatioShortCircuit", "Method": "WarmDispatch", "Project": "foundatio"},
                        {"Type": "HZendiatorUnknown", "Method": "WarmSend", "Project": "hooks"}):
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                make_plan([invalid])
        with self.assertRaisesRegex(ValueError, "Cannot identify one library"):
            library({"Type": "HZendiatorUnknown", "Method": "WarmSend"})

    def test_cross_project_log_keeps_exact_case_identity_and_order(self):
        plan, _ = make_plan(self.representative_cases())
        lines = []
        for row in plan:
            case = row["Case"]
            parameters = ", ".join(f"{name}={case[name]}" for name in ("Lifetime", "Count", "Asynchronous") if name in case)
            suffix = f" [{parameters}]" if parameters else ""
            lines.append(f"// Benchmark: {case['Type']}.{case['Method']}: Comparison(){suffix}\n")
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "run.log"
            path.write_text("".join(lines), encoding="utf-8")
            verify_log(plan, path)
            for invalid in (lines[:-1], [lines[1], *lines[1:]], [lines[1], lines[0], *lines[2:]]):
                path.write_text("".join(invalid), encoding="utf-8")
                with self.assertRaises(ValueError):
                    verify_log(plan, path)


class AggregateReportContracts(unittest.TestCase):
    def analyze(self, cases, reports):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            matrix = root / "matrix.json"
            matrix.write_text(json.dumps(cases), encoding="utf-8")
            results = root / "runs/custom/results"
            results.mkdir(parents=True)
            (results / "fixture-full.json").write_text(json.dumps({"Benchmarks": reports}), encoding="utf-8")
            (results.parent / "outcome.json").write_text(json.dumps({"cases": len(cases), "failures": 0}), encoding="utf-8")
            result = subprocess.run([sys.executable, str(Path(__file__).with_name("analyze.py")),
                                     str(root), "--matrix", str(matrix)], capture_output=True, text=True)
            path = root / "all-results.csv"
            if not path.exists():
                return result, []
            with path.open(encoding="utf-8", newline="") as stream:
                return result, list(csv.DictReader(stream))

    def report(self, case):
        return {"Type": case["Type"], "Method": case["Method"], "Project": "untrusted-project",
                "Parameters": ", ".join(f"{name}={case[name]}" for name in ("Lifetime", "Count", "Asynchronous") if name in case),
                "Statistics": {"Mean": 10.0, "Median": 9.9, "N": 12, "StandardDeviation": 0.1,
                               "ConfidenceInterval": {"Level": 12, "Lower": 9.5, "Upper": 10.5, "Margin": 0.5}},
                "Memory": {"BytesAllocatedPerOperation": 0}}

    def test_projects_come_from_declared_cases_and_confidence_is_preserved(self):
        cases = [{"Type": "ZendiatorSend0", "Method": "Typed", "Lifetime": "Scoped", "Project": "usecase"},
                 {"Type": "HZendiatorBenchmarks", "Method": "WarmSend", "Project": "hooks"},
                 {"Type": "MediatRShortCircuit", "Method": "WarmDispatch", "Project": "short"},
                 {"Type": "FoundatioStream5", "Method": "Full", "Count": 1024, "Asynchronous": False, "Project": "foundatio"}]
        result, rows = self.analyze(cases, [self.report(case) for case in cases])
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual({row["Type"]: row["Project"] for row in rows},
                         {case["Type"]: case["Project"] if case["Project"] != "usecase" else "" for case in cases})
        for row in rows:
            self.assertEqual((row["MeanNs"], row["AllocatedBytes"], row["ConfidenceLowerNs"],
                              row["ConfidenceUpperNs"], row["ConfidenceMarginNs"]), ("10.0", "0", "9.5", "10.5", "0.5"))
        source = self.report(cases[0])
        source["Statistics"]["N"] = 11
        result, single = self.analyze([cases[0]], [source])
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual((single[0]["N"], single[0]["ConfidenceLevel"]), ("11", "12"))
        old = self.report(cases[0])
        old["Statistics"].pop("ConfidenceInterval")
        result, rows = self.analyze([dict(cases[0], Project=None)], [old])
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual((rows[0]["Project"], rows[0]["ConfidenceLowerNs"], rows[0]["ConfidenceUpperNs"]), ("", "", ""))

    def test_ambiguous_unexpected_or_duplicate_results_cannot_be_aggregated(self):
        case = {"Type": "ZendiatorSend0", "Method": "Typed", "Lifetime": "Scoped"}
        report = self.report(case)
        for cases, reports, error in (
                ([case, dict(case, Project="usecase")], [report], "Duplicate predeclared case"),
                ([case], [dict(report, Type="ZendiatorSend5")], "Unexpected BDN result"),
                ([case], [report, report], "Duplicate BDN result"),
                ([case], [dict(report, Parameters="Lifetime=Scoped, Project=hooks")], "Unexpected BDN parameters")):
            with self.subTest(error=error):
                result, _ = self.analyze(cases, reports)
                self.assertNotEqual(result.returncode, 0)
                self.assertIn(error, result.stderr)


class ArtifactContracts(unittest.TestCase):
    def test_shared_dll_preflight_uses_bytes_and_rechecks_saved_identity(self):
        with tempfile.TemporaryDirectory() as directory:
            projects = {suite: Path(directory) / suite for suite in ("usecase", "hooks")}
            common = []
            original = b"Shared, Version=1.0.0.0; payload=baseline"
            changed = b"Shared, Version=1.0.0.0; payload=changed"
            for suite, project in projects.items():
                root = project / "bin/Release/net11.0"
                root.mkdir(parents=True)
                common.append(root / "Shared.dll")
                common[-1].write_bytes(original)
                (root / (suite + ".dll")).write_bytes(suite.encode())
                nested = root / "generated/bin/Release/net11.0"
                nested.mkdir(parents=True)
                (nested / "Shared.dll").write_bytes(suite.encode())
            session = {}
            driver.check_shared_binary_identity(projects, session)
            self.assertEqual(set(session["sharedDllPreflight"]), {"shared.dll"})
            self.assertEqual(set(session["sharedDllPreflight"]["shared.dll"]), set(projects))
            driver.check_shared_binary_identity(projects, session, resume=True)
            common[1].write_bytes(changed)
            with self.assertRaisesRegex(ValueError, "Shared DLL shared.dll differs") as error:
                driver.check_shared_binary_identity(projects, {})
            for path in common:
                self.assertIn(str(path.resolve()), str(error.exception))
                self.assertIn(driver.sha(path), str(error.exception))
            common[0].write_bytes(changed)
            with self.assertRaisesRegex(ValueError, "preflight identity changed; cannot resume"):
                driver.check_shared_binary_identity(projects, session, resume=True)
            with self.assertRaisesRegex(ValueError, "Missing shared DLL preflight identity"):
                driver.check_shared_binary_identity(projects, {}, resume=True)

    def test_missing_process_evidence_blocks_resume_before_child_evidence_exists(self):
        with tempfile.TemporaryDirectory() as directory:
            case = Path(directory)
            (case / "attempt-0001").mkdir()
            with self.assertRaisesRegex(RuntimeError, "No process containment evidence"):
                driver.check_abandoned(case)

    def test_legacy_and_unverified_markers_block_resume_even_if_parent_is_dead(self):
        with tempfile.TemporaryDirectory() as directory:
            case = Path(directory)
            attempt = case / "attempt-0001"
            attempt.mkdir()
            marker = attempt / "run.log.process.json"
            for record in ({"pid": 999999, "state": "interrupted"},
                           {"schemaVersion": 2, "pid": 999999, "state": "exited", "cleanupVerified": False}):
                driver.write_json(marker, record)
                with self.subTest(record=record), self.assertRaisesRegex(RuntimeError, "termination is unverified"):
                    driver.check_abandoned(case)

    def test_verified_interruption_can_resume_without_child_evidence(self):
        with tempfile.TemporaryDirectory() as directory:
            case = Path(directory)
            attempt = case / "attempt-0001"
            attempt.mkdir()
            driver.write_json(attempt / "run.log.process.json",
                              {"schemaVersion": 2, "state": "interrupted", "cleanupVerified": True})
            driver.check_abandoned(case)

    def test_unverified_gate_or_build_blocks_resume_before_completed_case_skip(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            driver.write_json(root / "restore.log.process.json",
                              {"schemaVersion": 2, "state": "exited", "cleanupVerified": True})
            driver.write_json(root / "build.log.process.json", {"schemaVersion": 2, "state": "running"})
            with self.assertRaisesRegex(RuntimeError, "termination is unverified"):
                driver.check_resume_ownership(root)

    def _firstsend_artifact(self, group, actual):
        case = {"Type": "ZendiatorSend0", "Method": "FirstSend", "Lifetime": "Scoped"}
        plan, _ = make_plan([case])
        attempt = group / "cases/0001/attempt-0001"
        (attempt / "results").mkdir(parents=True)
        (attempt / "results/fixture-full.json").write_text('{}')
        (attempt / "child-fixture.json").write_text('{}')
        log = "// Benchmark: ZendiatorSend0.FirstSend: Comparison(InvocationCount=16384, UnrollFactor=1) [Lifetime=Scoped]\n"
        log += "".join(f"WorkloadActual {i}: 16384 op, 1 ns\n" for i in range(12)) if actual else ""
        (attempt / "run.log").write_text(log, encoding="utf-8")
        record = {"attempt": attempt.name, "childSha256": "product", "childAssemblies": {"Zendiator": "product"}, "artifactGate": {"proofSha256": "fixture"}}
        session = {"revision": "fixture", "sdk": "fixture", "sourceDigest": "fixture", "runtime": "fixture", "artifactGateProtocol": "fixture"}
        return case, plan, record, session

    def test_firstsend_requires_actual_operations_for_custom_and_send_groups(self):
        for name in ("custom",):
            with self.subTest(group=name), tempfile.TemporaryDirectory() as directory:
                group = Path(directory) / name
                case, plan, record, session = self._firstsend_artifact(group, False)
                with patch.object(driver, "completed", return_value=record):
                    with self.assertRaisesRegex(ValueError, "actual-operation evidence"):
                        driver.finish_group(group, plan, [case], session)
                self.assertFalse((group / "run-info.json").exists())

    def test_valid_firstsend_operations_are_recorded_for_custom_group(self):
        with tempfile.TemporaryDirectory() as directory:
            group = Path(directory) / "custom"
            case, plan, record, session = self._firstsend_artifact(group, True)
            with patch.object(driver, "completed", return_value=record):
                driver.finish_group(group, plan, [case], session)
            info = json.loads((group / "run-info.json").read_text())
            self.assertEqual(info["firstSendActual"]["actualRows"], 12)
            self.assertEqual(info["firstSendActual"]["operationsPerActualRow"], 16384)

    def test_cold_outer_failure_requires_twelve_complete_fixed_invocation_rows(self):
        case = {"Type": "HZendiatorBenchmarks", "Method": "ColdOuterFailure", "Project": "hooks"}
        header = "// Benchmark: HZendiatorBenchmarks.ColdOuterFailure: Comparison(InvocationCount=16384, UnrollFactor=1)\n"
        rows = [f"WorkloadActual {index}: 16384 op, 1 ns\n" for index in range(1, 13)]
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "run.log"
            path.write_text(header + "".join(rows), encoding="utf-8")
            proof = driver.check_firstsend(path, [case])
            self.assertEqual((proof["cases"], proof["actualRows"], proof["operationsPerActualRow"]), (1, 12, 16384))
            for invalid in (rows[:-1], [rows[0].replace("16384", "1"), *rows[1:]]):
                path.write_text(header + "".join(invalid), encoding="utf-8")
                with self.assertRaisesRegex(ValueError, "actual-operation evidence"):
                    driver.check_firstsend(path, [case])

    def test_explicit_null_optional_parameters_match_omitted_plan_and_analysis(self):
        omitted = {"Type": "ZendiatorNotification1", "Method": "Dispatch"}
        explicit = dict(omitted, Lifetime=None, Count=None, Asynchronous=None)
        self.assertEqual(make_plan([explicit]), make_plan([omitted]))
        self.assertIn("Count", explicit)  # Normalization does not mutate the caller's matrix.
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            matrix = root / "matrix.json"
            matrix.write_text(json.dumps([explicit]))
            results = root / "runs/custom/results"
            results.mkdir(parents=True)
            (results / "fixture-full.json").write_text(json.dumps({"Benchmarks": [dict(omitted, Parameters="")]}))
            driver.write_json(root / "runs/custom/outcome.json", {"cases": 1, "failures": 0})
            result = subprocess.run([sys.executable, str(Path(__file__).with_name("analyze.py")),
                                     str(root), "--matrix", str(matrix)], capture_output=True, text=True)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertIn("custom: 1/1 cases", result.stdout)
            with (root / "all-results.csv").open(newline="") as file:
                row = next(csv.DictReader(file))
            self.assertEqual((row["Lifetime"], row["Count"], row["Asynchronous"]), ("", "", ""))


class ProcessIdentityContracts(unittest.TestCase):
    def test_windows_denied_identity_requires_a_strictly_later_cim_birth(self):
        birth = 639301733877082028
        identity = {"pid": 123, "platform": "windows", "startToken": str(birth)}
        for delta in (-1, 0, 9999, 10000, 10001, 3396172212):
            with self.subTest(delta=delta):
                error = owned_process._WindowsQueryError(123, "native denied", 5)
                response = SimpleNamespace(stdout=json.dumps({"pid": 123, "creationTicks": str(birth + delta)}))
                with (patch.object(owned_process, "os", SimpleNamespace(name="nt", environ={"SystemRoot": r"C:\Windows"})),
                      patch.object(owned_process, "process_snapshot", side_effect=error),
                      patch.object(owned_process.subprocess, "run", return_value=response) as query):
                    if delta > 10000:
                        self.assertFalse(owned_process.process_alive(identity))
                    else:
                        with self.assertRaises(owned_process._WindowsQueryError) as raised:
                            owned_process.process_alive(identity)
                        self.assertIs(raised.exception, error)
                args, options = query.call_args
                self.assertEqual(args[0][0], r"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe")
                self.assertIn("-NoProfile", args[0])
                self.assertIn("-NonInteractive", args[0])
                self.assertIn("ProcessId = 123", args[0][-1])
                self.assertIs(options["shell"], False)
                self.assertEqual(options["creationflags"], 0x08000000)
                self.assertEqual(options["timeout"], 10)
                self.assertTrue(options["check"])

    def test_windows_cim_unknown_or_invalid_evidence_preserves_native_error(self):
        birth = 639301733877082028
        identity = {"pid": 123, "platform": "windows", "startToken": str(birth)}
        valid = {"pid": 123, "creationTicks": str(birth + 10001)}
        invalid = [None, [], [valid, valid], {}, dict(valid, pid=124), dict(valid, pid="123"),
                   dict(valid, pid=True), dict(valid, extra=1)]
        invalid.extend(dict(valid, creationTicks=ticks) for ticks in
                       (None, birth + 10001, float(birth), "", "0", "-1", "+639301733877092029",
                        "0639301733877092029", "639301733877092029 ", "1e18", "9999999999999999999"))
        outcomes = [SimpleNamespace(stdout=json.dumps(value)) for value in invalid]
        outcomes.extend((SimpleNamespace(stdout="not JSON"), subprocess.TimeoutExpired("powershell", 10),
                         subprocess.CalledProcessError(1, "powershell"), OSError("CIM unavailable")))
        for outcome in outcomes:
            with self.subTest(outcome=outcome):
                error = owned_process._WindowsQueryError(123, "native denied", 5)
                with (patch.object(owned_process, "os", SimpleNamespace(name="nt", environ={"SystemRoot": r"C:\Windows"})),
                      patch.object(owned_process, "process_snapshot", side_effect=error),
                      patch.object(owned_process.subprocess, "run", **(
                          {"side_effect": outcome} if isinstance(outcome, Exception) else {"return_value": outcome}))):
                    with self.assertRaises(owned_process._WindowsQueryError) as raised:
                        owned_process.process_alive(identity)
                    self.assertIs(raised.exception, error)

    def test_cim_does_not_replace_native_identity_or_other_failure_paths(self):
        identity = {"pid": 123, "platform": "windows", "startToken": "639301733877082028"}
        for snapshot, expected in ((dict(identity, state="running"), True),
                                   (dict(identity, state="terminated"), False), (None, False),
                                   (dict(identity, state="running", startToken="639301733877082029"), False)):
            with (patch.object(owned_process, "os", SimpleNamespace(name="nt")),
                  patch.object(owned_process, "process_snapshot", return_value=snapshot),
                  patch.object(owned_process, "_windows_cim_creation") as query):
                self.assertIs(owned_process.process_alive(identity), expected)
                query.assert_not_called()
        for error in (owned_process._WindowsQueryError(123, "not denied", 87),
                      owned_process._WindowsQueryError(124, "other PID", 5), RuntimeError("unstructured denial")):
            with (patch.object(owned_process, "os", SimpleNamespace(name="nt")),
                  patch.object(owned_process, "process_snapshot", side_effect=error),
                  patch.object(owned_process, "_windows_cim_creation") as query):
                with self.assertRaises(RuntimeError) as raised:
                    owned_process.process_alive(identity)
                self.assertIs(raised.exception, error)
                query.assert_not_called()
        error = owned_process._WindowsQueryError(123, "native denied", 5)
        with (patch.object(owned_process, "os", SimpleNamespace(name="nt")),
              patch.object(owned_process, "process_snapshot", side_effect=error),
              patch.object(owned_process, "_windows_cim_creation") as query):
            with self.assertRaises(owned_process._WindowsQueryError) as raised:
                owned_process.process_identity(123)
            self.assertIs(raised.exception, error)
            query.assert_not_called()
        linux = {"pid": 123, "platform": "linux", "startToken": "00000000-0000-0000-0000-000000000001:123"}
        with (patch.object(owned_process, "os", SimpleNamespace(name="posix")),
              patch.object(owned_process.sys, "platform", "linux"),
              patch.object(owned_process, "process_snapshot", side_effect=error),
              patch.object(owned_process, "_windows_cim_creation") as query):
            with self.assertRaises(owned_process._WindowsQueryError) as raised:
                owned_process.process_alive(linux)
            self.assertIs(raised.exception, error)
            query.assert_not_called()

    def test_cim_rejects_invalid_pid_before_launch(self):
        for pid in (True, 0, -1, "123", 0x100000000):
            with self.subTest(pid=pid), patch.object(owned_process, "os", SimpleNamespace(name="nt")), \
                 patch.object(owned_process.subprocess, "run") as query:
                with self.assertRaisesRegex(RuntimeError, "PID"):
                    owned_process._windows_cim_creation(pid)
                query.assert_not_called()

    def windows_snapshot_api(self, creation_time, exit_code):
        from ctypes import wintypes as w
        api = Mock(spec=("OpenProcess", "GetProcessTimes", "GetExitCodeProcess", "CloseHandle"))
        api.OpenProcess.return_value = 12345
        api.OpenProcess.side_effect = lambda rights, inherit, pid: api.OpenProcess.return_value if rights == 0x1000 else 0
        def times(handle, creation, exit_time, kernel, user):
            value = owned_process.ctypes.cast(creation, owned_process.ctypes.POINTER(w.FILETIME)).contents
            value.dwHighDateTime, value.dwLowDateTime = creation_time >> 32, creation_time & 0xffffffff
            return 1
        def status(handle, exit_pointer):
            owned_process.ctypes.cast(exit_pointer, owned_process.ctypes.POINTER(w.DWORD)).contents.value = exit_code
            return 1
        api.GetProcessTimes.side_effect = times
        api.GetExitCodeProcess.side_effect = status
        api.CloseHandle.return_value = 1
        return api

    def test_windows_snapshot_uses_only_query_rights_and_exact_handle_identity(self):
        birth = 0x0123456789abcdef
        tokens = []
        for exit_code, ticks in ((259, birth), (0, birth), (42, birth), (259, birth + 1)):
            with self.subTest(exit_code=exit_code, ticks=ticks):
                api = self.windows_snapshot_api(ticks, exit_code)
                with (patch.object(owned_process, "os", SimpleNamespace(name="nt")),
                      patch.object(owned_process.ctypes, "WinDLL", return_value=api, create=True),
                      patch.object(owned_process.ctypes, "get_last_error", return_value=5, create=True)):
                    snapshot = owned_process.process_snapshot(123)
                self.assertEqual(snapshot, {"pid": 123, "platform": "windows",
                                 "startToken": str(ticks + 504911232000000000),
                                 "state": "running" if exit_code == 259 else "terminated"})
                tokens.append(int(snapshot["startToken"]))
                api.OpenProcess.assert_called_once_with(0x1000, False, 123)
                self.assertEqual(api.GetProcessTimes.call_args.args[0], api.OpenProcess.return_value)
                self.assertEqual(api.GetExitCodeProcess.call_args.args[0], api.OpenProcess.return_value)
                api.CloseHandle.assert_called_once_with(api.OpenProcess.return_value)
        self.assertEqual(tokens[-1] - tokens[0], 1)

    def test_windows_snapshot_query_failures_stay_unidentifiable(self):
        for function, error in (("OpenProcess", 87), ("OpenProcess", 5), ("GetProcessTimes", 5),
                                ("GetProcessTimes", 87), ("GetExitCodeProcess", 5), ("GetExitCodeProcess", 87)):
            with self.subTest(function=function, error=error):
                api = self.windows_snapshot_api(123, 259)
                failed = getattr(api, function)
                failed.side_effect, failed.return_value = None, 0
                with (patch.object(owned_process, "os", SimpleNamespace(name="nt")),
                      patch.object(owned_process.ctypes, "WinDLL", return_value=api, create=True),
                      patch.object(owned_process.ctypes, "get_last_error", return_value=error, create=True)):
                    if function == "OpenProcess" and error == 87:
                        self.assertIsNone(owned_process.process_snapshot(123))
                    else:
                        with self.assertRaisesRegex(RuntimeError, f"WinError {error}"):
                            owned_process.process_snapshot(123)
                if function == "OpenProcess":
                    api.CloseHandle.assert_not_called()
                    api.GetProcessTimes.assert_not_called()
                else:
                    api.CloseHandle.assert_called_once_with(api.OpenProcess.return_value)
                if function != "GetExitCodeProcess":
                    api.GetExitCodeProcess.assert_not_called()

    def test_current_process_identity_is_read_without_signals(self):
        identity = owned_process.process_identity(os.getpid())
        self.assertTrue(driver.process_alive(identity))
        prefix, separator, last = identity["startToken"].rpartition(":")
        reused = dict(identity, startToken=(prefix + separator if separator else "") + str(int(last) + 1))
        self.assertFalse(driver.process_alive(reused))


    def test_linux_stat_parser_distinguishes_zombie_and_terminated_with_same_identity(self):
        for state in ("Z", "X", "R"):
            fields = [state] + ["0"] * 18 + ["42"] + ["0"] * 12
            snapshot = owned_process.linux_snapshot_from_stat(123, "123 (name with ) brackets) " + " ".join(fields), "00000000-0000-0000-0000-000000000001")
            self.assertEqual(snapshot["startToken"], "00000000-0000-0000-0000-000000000001:42")
            self.assertEqual(snapshot["state"], "running" if state == "R" else "terminated")

    def test_unidentifiable_process_or_missing_identity_blocks_resume(self):
        for identity in (None, {}, {"pid": 123, "platform": "linux"}, {"pid": 123, "platform": "windows", "startToken": "unknown"}):
            with self.subTest(identity=identity), self.assertRaisesRegex(RuntimeError, "identity"):
                driver.process_alive(identity)
        identity = {"pid": 123, "platform": "windows" if os.name == "nt" else "linux",
                    "startToken": "638000000000000123" if os.name == "nt" else "00000000-0000-0000-0000-000000000001:123"}
        with patch.object(owned_process, "process_snapshot", side_effect=RuntimeError("identity denied")):
            with self.assertRaisesRegex(RuntimeError, "identity denied"):
                driver.process_alive(identity)


@unittest.skipUnless(os.environ.get("ZENDIATOR_DRIVER_PROCESS_FIXTURES") == "1", "process fixture opt-in required")
class ProcessContainment(unittest.TestCase):
    def test_direct_parent_exit_does_not_leave_owned_descendant_or_stop_unrelated_process(self):
        unrelated = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(30)"])
        try:
            with tempfile.TemporaryDirectory() as directory:
                root = Path(directory)
                code = "import subprocess,sys; subprocess.Popen([sys.executable,'-c','import time; time.sleep(30)'])"
                with self.assertRaisesRegex(RuntimeError, "live owned descendants"):
                    driver.run_logged([sys.executable, "-c", code], root / "run.log", os.environ.copy())
                marker = json.loads((root / "run.log.process.json").read_text())
                self.assertTrue(marker["cleanupVerified"])
                self.assertEqual(marker["state"], "failed")
                self.assertIsNone(unrelated.poll())
        finally:
            unrelated.terminate()
            unrelated.wait(timeout=10)

    @unittest.skipUnless(sys.platform.startswith("linux"), "POSIX SIGINT reproduction")
    def test_sigint_before_child_evidence_cleans_session_and_allows_verified_resume(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            ready = root / "ready"
            child_code = ("import pathlib,subprocess,sys,time; "
                          "subprocess.Popen([sys.executable,'-c','import time; time.sleep(30)']); "
                          f"pathlib.Path({str(ready)!r}).write_text('ready'); time.sleep(30)")
            script = root / "interrupt_fixture.py"
            script.write_text("import os,sys\nfrom pathlib import Path\n"
                              f"sys.path.insert(0, {str(Path(__file__).parent)!r})\nimport run_interleaved as d\n"
                              f"d.run_logged([sys.executable,'-c',{child_code!r}], Path({str(root / 'run.log')!r}), os.environ.copy())\n")
            process = subprocess.Popen([sys.executable, str(script)], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            try:
                deadline = time.monotonic() + 10
                while not ready.exists() and process.poll() is None and time.monotonic() < deadline:
                    time.sleep(0.05)
                self.assertTrue(ready.exists())
                process.send_signal(signal.SIGINT)
                process.wait(timeout=25)
                marker = json.loads((root / "run.log.process.json").read_text())
                self.assertTrue(marker["cleanupVerified"])
                self.assertEqual(marker["state"], "interrupted")
                self.assertFalse(list(root.glob("child-*.json")))
                driver.check_owned_markers(root)
            finally:
                if process.poll() is None:
                    process.send_signal(signal.SIGINT)
                    process.wait(timeout=25)


if __name__ == "__main__":
    unittest.main()
