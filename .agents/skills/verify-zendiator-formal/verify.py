import argparse
import hashlib
import io
import json
import os
import re
import shutil
import subprocess
import sys
import xml.etree.ElementTree as ET
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
JAR_SHA = "936a262061c914694dfd669a543be24573c45d5aa0ff20a8b96b23d01e050e88"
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


def tla(value):
    if isinstance(value, bool):
        return "TRUE" if value else "FALSE"
    if isinstance(value, str):
        return json.dumps(value)
    if isinstance(value, dict):
        return "[" + ", ".join(k + " |-> " + tla(v) for k, v in value.items()) + "]"
    if isinstance(value, list):
        return "<<" + ", ".join(tla(v) for v in value) + ">>"
    raise ValueError(f"Unsupported observation: {value!r}")


def model_check(out, probe, model, java, jar):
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
        module, measurements = "StreamClose", "StreamObservations"
        definitions = "Streams == " + tla(obs)
        domain = {"streamCases": len(obs)}
    else:
        module, measurements = "RequestUnions", "Observations"
        registrations = obs["configurations"]
        definitions = "Registrations == " + tla(registrations) + "\nCalls == " + tla(obs["calls"])
        domain = {"registrations": len(registrations), "dispatches": len(obs["calls"])}
    (location / (measurements + ".tla")).write_text(f"---- MODULE {measurements} ----\n{definitions}\n====\n", encoding="utf-8")
    for extension in (".tla", ".cfg"):
        shutil.copyfile(HERE / (module + extension), location / (module + extension))
    jvm = [java, "-XX:+UseParallelGC", "-Xmx256m", "-cp", str(jar.resolve()), "tlc2.TLC", "-workers", "1",
           "-config", module + ".cfg", module + ".tla"]
    code = run(jvm, location, location / "tlc.log")
    log = (location / "tlc.log").read_text(encoding="utf-8", errors="replace")
    counts = re.search(r"([\d,]+) states generated, ([\d,]+) distinct states found", log)
    status = "PASS" if code == 0 and counts and "No error has been found" in log else "FAIL"
    return {"status": status, "tlcExit": code, "states": int(counts[2].replace(",", "")) if counts else None,
            "observationsSha256": sha(raw), "tlcLogSha256": sha(location / "tlc.log"), **domain}, code or int(status != "PASS")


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
    jar = Path(os.environ.get("TLA2TOOLS", Path.home() / ".agents/tools/tlc-1.7.4/tla2tools.jar"))
    if sha(jar) != JAR_SHA:
        raise ValueError("Use the TLC 1.7.4 JAR documented in SKILL.md")
    java_home = os.environ.get("JAVA_HOME")
    java = str(Path(java_home) / "bin" / ("java.exe" if os.name == "nt" else "java")) if java_home else "java"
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
        receipts[model], code = model_check(out, probe, model, java, jar)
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
               "tlcJarSha256": JAR_SHA, "generatorSha256": sha(generator), "runtimeAssemblySha256": runtime,
               "generatedForwarder": {"path": str(emit), "sha256": sha(emit)}, "generatedStreamOwners": generated,
               "probeSha256": sha(probe), "packages": packages, "packageManifestSha256": args.manifest_sha256,
               "packageSourceCommit": args.source_commit}
    (out / "verification.json").write_text(json.dumps(receipt, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(receipts))
    return status_code


if __name__ == "__main__":
    sys.exit(main())
