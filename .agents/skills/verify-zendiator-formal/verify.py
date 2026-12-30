import argparse
import hashlib
import io
import json
import os
import platform
import re
import shutil
import subprocess
import sys
import xml.etree.ElementTree as ET
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
SPOCK_VERSION = "0.21.0"
SPOCK_SHAS = {
    ("windows", "x86_64"): "b815681d3657a20a821b57c3f7e942f92411cb49c88e79d705825ac91e19b3ed",
    ("linux", "x86_64"): "9a9f407fe1debe87283792157a75b4f1303cb07229cdb9b3522f9c7da3d7565e",
    ("linux", "aarch64"): "ec0144b529917f64875a4a0ec9e1a4a56fe490cf6160307b74339dfcd02c7f10",
    ("darwin", "x86_64"): "152235122d14e49027315edd6bc7251853d006e68902f7ab79b0e2893731459a",
    ("darwin", "aarch64"): "bbe3ca87daa778252c56ded17ce9ad728102930c6a59a229964962c1034b5985",
}
ASSETS = {name: [f"lib/{tfm}/{name}.dll" for tfm in ("net10.0", "net11.0")]
          for name in ("Zendiator", "Zendiator.Abstractions", "Zendiator.PubSub", "Zendiator.Testing", "Zendiator.AspNetCore")}
ASSETS["Zendiator"].append("analyzers/dotnet/cs/Zendiator.SourceGenerator.dll")
ASSETS["Zendiator.CodeFixes"] = ["analyzers/dotnet/cs/Zendiator.CodeFixes.dll", "analyzers/dotnet/cs/Zendiator.CodeFixes.Analyzers.dll"]


def sha(path):
    return hashlib.sha256(file_bytes(path)).hexdigest()


def file_bytes(path):
    if os.name == "nt" and path.is_absolute() and not str(path).startswith("\\\\"):
        path = Path("//?/" + path.as_posix())
    return path.read_bytes()


def run(command, cwd, log, env=None):
    with log.open("wb") as stream:
        result = subprocess.run(command, cwd=cwd, env=env, stdout=stream, stderr=subprocess.STDOUT)
    print(f"{log.name} exit {result.returncode} ({log})", flush=True)
    if result.returncode:
        print(log.read_text(encoding="utf-8", errors="replace")[-3200:], file=sys.stderr)
    return result.returncode


def extract_packages(feed, manifest_sha, commit, target):
    raw = file_bytes(feed / "manifest.json")
    if hashlib.sha256(raw).hexdigest() != manifest_sha:
        raise ValueError("Package manifest differs from the supplied SHA-256")
    manifest = json.loads(raw)
    version = manifest["Version"]
    if manifest["SourceCommit"] != commit or not re.fullmatch("[0-9a-f]{40}", commit):
        raise ValueError("Release manifest source commit differs")
    paths = ["src/**/*.cs", "src/**/*.csproj", "src/**/*.props", "src/**/*.targets", "src/**/README.md",
             "Directory.Build.props", "global.json", "README.md", "docs/icon/icon.png"]
    subprocess.run(["git", "diff", "--quiet", commit, "--", *paths], cwd=ROOT, check=True)
    tracked = subprocess.check_output(["git", "ls-files", "--", *paths], cwd=ROOT, text=True).splitlines()
    sources = {s["Path"]: s["SHA256"].lower() for s in manifest["Sources"]}
    if set(tracked) != sources.keys() or any(sha(ROOT / name) != digest for name, digest in sources.items()):
        raise ValueError("Package input inventory differs from the release manifest")
    published = {f["Name"]: f["SHA256"].lower() for f in manifest["Files"] if f["Name"].endswith(".nupkg")}
    if published.keys() != {f"{name}.{version}.nupkg" for name in ASSETS}:
        raise ValueError(f"Expected the exact {len(ASSETS)} release packages")
    target.mkdir()
    packages = {}
    for name, members in ASSETS.items():
        path = feed / f"{name}.{version}.nupkg"
        archive = file_bytes(path)
        checksum = hashlib.sha256(archive).hexdigest()
        if checksum != published[path.name]:
            raise ValueError(f"Package SHA-256 differs: {path.name}")
        with zipfile.ZipFile(io.BytesIO(archive)) as z:
            nuspec, = [s for s in z.namelist() if s.endswith(".nuspec")]
            metadata = ET.fromstring(z.read(nuspec)).find("{*}metadata")
            if (metadata.findtext("{*}id") != name or metadata.findtext("{*}version") != version
                    or metadata.find("{*}repository").get("commit") != commit):
                raise ValueError(f"Unexpected package identity in {path}")
            for member in members:
                if z.namelist().count(member) != 1:
                    raise ValueError(f"Expected one {member} in {path}")
                (target / member).parent.mkdir(exist_ok=True, parents=True)
                (target / member).write_bytes(z.read(member))
        packages[name] = {"file": str(path), "sha256": checksum,
                          "members": {m: sha(target / m) for m in members}}
    return packages


def resolve_spock():
    system = platform.system().lower()
    machine = platform.machine().lower()
    arch = "x86_64" if machine in ("amd64", "x86_64") else ("aarch64" if machine in ("arm64", "aarch64") else machine)
    expected = SPOCK_SHAS.get((system, arch))
    if not expected:
        raise ValueError(f"Unsupported platform for pinned Spock {SPOCK_VERSION}: {system}/{arch}")
    name = "spock.exe" if os.name == "nt" else "spock"
    env_spock = os.environ.get("SPOCK")
    if env_spock:
        candidate = Path(env_spock)
    else:
        pinned = Path.home() / ".agents/tools/spock" / name
        if pinned.is_file():
            candidate = pinned
        else:
            found = shutil.which(name)
            candidate = Path(found) if found else pinned
    if not candidate.is_file():
        raise ValueError(f"Spock {SPOCK_VERSION} executable not found: {candidate}")
    actual = sha(candidate)
    if actual != expected:
        raise ValueError(f"Use the pinned Spock {SPOCK_VERSION} binary documented in SKILL.md (expected {expected}, got {actual})")
    return candidate.resolve(), actual


def spock_value(value):
    if isinstance(value, bool):
        return "true" if value else "false"
    if isinstance(value, str):
        return json.dumps(value)
    if isinstance(value, list):
        return "[" + ", ".join(spock_value(v) for v in value) + "]"
    raise ValueError(f"Unsupported observation: {value!r}")


def render_union_observations(obs):
    registrations = obs["configurations"]
    calls = obs["calls"]
    reg_items = ",\n        ".join(spock_value(r) for r in registrations)
    call_items = ",\n        ".join(
        "CallObservation {\n"
        f"            form: {spock_value(c['form'])},\n"
        f"            token_kind: {spock_value(c['tokenKind'])},\n"
        f"            mode: {spock_value(c['mode'])},\n"
        f"            events: {spock_value(c['events'])},\n"
        f"            outcome: {spock_value(c['outcome'])},\n"
        f"            pending: {spock_value(c['pending'])},\n"
        "        }"
        for c in calls
    )
    return (
        "struct CallObservation {\n"
        "    form: String,\n"
        "    token_kind: String,\n"
        "    mode: String,\n"
        "    events: Seq<String>,\n"
        "    outcome: String,\n"
        "    pending: Bool,\n"
        "}\n\n"
        "fn registrations() -> Seq<String> {\n"
        f"    [\n        {reg_items},\n    ]\n"
        "}\n\n"
        "fn calls() -> Seq<CallObservation> {\n"
        f"    [\n        {call_items},\n    ]\n"
        "}\n"
    )


def render_stream_observations(obs):
    stream_items = ",\n        ".join(
        "StreamObservation {\n"
        f"            api: {spock_value(s['api'])},\n"
        f"            flow: {spock_value(s['flow'])},\n"
        f"            delayed: {spock_value(s['delayed'])},\n"
        f"            cleanup_fault: {spock_value(s['cleanupFault'])},\n"
        f"            events: {spock_value(s['events'])},\n"
        f"            outcome: {spock_value(s['outcome'])},\n"
        f"            pending: {spock_value(s['pending'])},\n"
        f"            repeat: {spock_value(s['repeat'])},\n"
        "        }"
        for s in obs
    )
    return (
        "struct StreamObservation {\n"
        "    api: String,\n"
        "    flow: String,\n"
        "    delayed: Bool,\n"
        "    cleanup_fault: Bool,\n"
        "    events: Seq<String>,\n"
        "    outcome: String,\n"
        "    pending: Bool,\n"
        "    repeat: String,\n"
        "}\n\n"
        "fn streams() -> Seq<StreamObservation> {\n"
        f"    [\n        {stream_items},\n    ]\n"
        "}\n"
    )


def model_check(out, probe, model, spock):
    location = out / model
    location.mkdir()
    raw = location / "observations.json"
    command = ["dotnet", str(probe), str(raw)]
    if model == "stream":
        command.append("stream")
    code = run(command, HERE, location / "probe.log")
    if code:
        return {"status": "FAIL", "probeExit": code}, code
    obs = json.loads(raw.read_bytes())
    if model == "stream":
        module, measurements = "StreamClose", "stream_observations"
        body = render_stream_observations(obs)
        domain = {"streamCases": len(obs)}
    else:
        module, measurements = "RequestUnions", "observations"
        body = render_union_observations(obs)
        domain = {"registrations": len(obs["configurations"]), "dispatches": len(obs["calls"])}
    (location / (measurements + ".spock")).write_text(body, encoding="utf-8")
    shutil.copyfile(HERE / (module + ".spock"), location / (module + ".spock"))
    cmd = [str(spock), "check", "--json", "--exact", "--no-cache", "--no-config", "--workers", "1",
           "--root", str(location), str(location / (module + ".spock"))]
    code = run(cmd, location, location / "spock.log")
    log = (location / "spock.log").read_text(encoding="utf-8", errors="replace")
    rows = []
    for line in log.splitlines():
        line = line.strip()
        if not line:
            continue
        try:
            parsed = json.loads(line)
        except json.JSONDecodeError:
            continue
        if isinstance(parsed, dict) and parsed.get("model") == "fixed":
            rows.append(parsed)
    report = rows[0] if len(rows) == 1 else None
    passed = (
        code == 0
        and report is not None
        and report.get("passed") is True
        and report.get("expectation_matched") is True
        and report.get("outcome", {}).get("kind") == "ok"
        and not report.get("unchecked")
    )
    status = "PASS" if passed else "FAIL"
    return {
        "status": status,
        "spockExit": code,
        "states": report.get("distinct") if report else None,
        "generated": report.get("generated") if report else None,
        "depth": report.get("depth") if report else None,
        "observationsSha256": sha(raw),
        "spockLogSha256": sha(location / "spock.log"),
        **domain,
    }, code or int(status != "PASS")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", required=True, type=Path)
    parser.add_argument("--model", choices=("union", "stream", "all"), default="all")
    parser.add_argument("--packages", type=Path)
    parser.add_argument("--manifest-sha256")
    parser.add_argument("--source-commit")
    args = parser.parse_args()
    package_args = (args.packages, args.manifest_sha256, args.source_commit)
    if any(package_args) and not all(package_args):
        parser.error("Supply --packages, --manifest-sha256 and --source-commit together")
    out = args.out.resolve()
    out.mkdir(parents=True, exist_ok=False)
    spock, spock_sha = resolve_spock()
    sdk = HERE
    compiled = out / "artifacts"
    build = [str(HERE / "Probe.csproj"), "-c", "Release", "--artifacts-path", str(compiled), "-m:1",
             "-p:EmitCompilerGeneratedFiles=true", "-fl", f"-flp:logfile={out / 'msbuild.log'};verbosity=normal"]
    packages = {}
    if args.packages:
        packages = extract_packages(args.packages.resolve(), args.manifest_sha256, args.source_commit, out / "packages")
        build.append("-p:FormalPackageAssets=" + str(out / "packages"))
    env = os.environ.copy()
    wrapper = Path.home() / ".agents/skills/rtk-dotnet-verify/scripts/Invoke-RtkDotNet.ps1"
    if wrapper.is_file() and shutil.which("pwsh"):
        env["ZENDIATOR_FORMAL_BUILD_ARGS"] = json.dumps(build)
        env["ZENDIATOR_FORMAL_BUILD_WRAPPER"] = str(wrapper)
        command = ["pwsh", "-NoProfile", "-NonInteractive", "-Command",
                   "$items = [string[]]($env:ZENDIATOR_FORMAL_BUILD_ARGS | ConvertFrom-Json); "
                   "& $env:ZENDIATOR_FORMAL_BUILD_WRAPPER -Action build -Arguments $items; exit $LASTEXITCODE"]
    else:
        command = ["dotnet", "build", *build]
    code = run(command, sdk, out / "build.log", env)
    if code:
        return code
    probe, = (compiled / "bin/Probe").rglob("Probe.dll")
    emit, = (compiled / "obj/Probe").rglob("Generated_Formal.Composition.g.cs")
    (out / "forwarder.g.cs").write_bytes(file_bytes(emit))
    analyzers, = (compiled / "obj/Probe").rglob("formal-analyzers.txt")
    generator, = [Path(line) for line in analyzers.read_text(encoding="utf-8-sig").splitlines()
                  if Path(line).name == "Zendiator.SourceGenerator.dll"]
    runtime = {name: sha(probe.parent / (name + ".dll")) for name in ("Zendiator", "Zendiator.Abstractions")}
    if packages:
        if generator.resolve() != (out / "packages/analyzers/dotnet/cs/Zendiator.SourceGenerator.dll").resolve():
            raise ValueError("The compiler used a different source generator")
        for name, digest in runtime.items():
            if digest != sha(out / "packages/lib/net11.0" / (name + ".dll")):
                raise ValueError(f"The probe loaded a different {name} assembly")
    receipts = {}
    status_code = 0
    for model in (("union", "stream") if args.model == "all" else (args.model,)):
        receipts[model], code = model_check(out, probe, model, spock)
        status_code = status_code or code
    generated = {}
    for path in (compiled / "obj/Probe").rglob("*.g.cs"):
        body = file_bytes(path)
        if b"global::StreamItems" in body and b"CloseAsync" in body:
            generated[path.name] = hashlib.sha256(body).hexdigest()
    if "stream" in receipts and not generated:
        raise ValueError("No generated stream owner was found")
    receipt = {"status": "PASS" if status_code == 0 else "FAIL", "models": receipts,
               "commit": subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip(),
               "sdk": subprocess.check_output(["dotnet", "--version"], cwd=HERE, text=True).strip(),
               "spockVersion": SPOCK_VERSION, "spockSha256": spock_sha, "generatorSha256": sha(generator), "runtimeAssemblySha256": runtime,
               "generatedForwarder": {"path": str(emit), "sha256": sha(emit)}, "generatedStreamOwners": generated,
               "probeSha256": sha(probe), "packages": packages, "packageManifestSha256": args.manifest_sha256,
               "packageSourceCommit": args.source_commit}
    (out / "verification.json").write_text(json.dumps(receipt, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(receipts))
    return status_code


if __name__ == "__main__":
    sys.exit(main())
