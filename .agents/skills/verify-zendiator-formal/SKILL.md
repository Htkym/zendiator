---
name: verify-zendiator-formal
description: Run the bounded implementation-conformance model for named request-union registration and typed forwarding when changing Zendiator, its generator, or a release candidate.
---

# Verify named request unions

Use this check when changing `ZendiatorConfiguration.RequestUnion`, `Snapshot`, `GetFingerprint`, `RequestUnionBinding`, `ZendiatorRequestUnionGuard`, the generated typed `SendAsync` route or its cancellation and hook behavior. The [public contract inventory](coverage.md) identifies the other package-consumer checks. Use the companion [verify-zendiator](../verify-zendiator/SKILL.md) for those journeys.

The probe compiles the actual generator and runtime or reads their assemblies from a digest-pinned release feed. It records public calls before the independent TLA+ specification sees them. TLC checks all 120 nonempty registration prefixes of length at most four and all 36 dispatch combinations. The complete model contains 157 reachable states including its initial state.

| Property | Product evidence and effect |
| --- | --- |
| `InputCoverage` | Two distinct union registrations and a snapshot generate a ternary tree. Every dispatch input occurs exactly once in the domain of the observations. |
| `Registration` | Run the actual `RequestUnion<TUnion>()` and `Snapshot()`. A second declaration of the same type and every operation after the first snapshot throw. The public fingerprint distinguishes four declared sets and is independent of declaration order. |
| `Forwarding` | The generated facade receives an empty union, a reference case, or a zero-valued struct case. Empty throws `ArgumentException` with parameter `request`, including with a cancelled token. A pre-cancelled valid case reports that token. Otherwise exactly the selected hook and typed handler see the original token and transformed payload. The caller observes the returned value or original exception and whether the operation was pending. |

The three token inputs are default, live and pre-cancelled. The four handler behaviors are immediate success/fault and pending success/fault. Each call uses a fresh DI scope. The producer is completed explicitly after the caller has observed `IsCompleted`. Registration is sequential. The model assumes a conforming C# 15 compiler, CLR, DI provider and single consumption of each `ValueTask`. Its equivalence of public fingerprints uses SHA-256 of the original strings. The probe retains the strings and ordered callbacks in `observations.json`.

## Run

Use Python 3.10 or newer, the .NET 11 SDK selected by the adjacent `global.json`, Java and the TLC 1.7.4 `tla2tools.jar` with SHA-256 `936a262061c914694dfd669a543be24573c45d5aa0ff20a8b96b23d01e050e88`. Set `JAVA_HOME` or put Java on PATH. Set `TLA2TOOLS` to that JAR, or use the installed copy under `~/.agents/tools/tlc-1.7.4/`. From the repository root, use a new output directory outside the checkout. The program uses the installed `rtk-dotnet-verify` build wrapper when available and keeps the same-run MSBuild log.

~~~powershell
python -I -B .agents/skills/verify-zendiator-formal/verify.py --out ../formal-source
~~~

For a release, obtain the feed directory, manifest digest and source commit from the release owner. Use those three values as `$feed`, `$manifestSha` and `$sourceCommit`. Run on the integrated checkout. The verifier checks the manifest digest, its C# file inventory and the three archive hashes and nuspec commits. It compiles against the exact two runtime contract DLLs and loads the packaged generator as an analyzer. The separately inventoried CodeFix DLL has its own behavioral check in the companion skill.

~~~powershell
python -I -B .agents/skills/verify-zendiator-formal/verify.py --packages $feed --manifest-sha256 $manifestSha --source-commit $sourceCommit --out ../formal-packages
~~~

Inspect `verification.json`, `msbuild.log`, `forwarder.g.cs`, `observations.json`, `Observations.tla` and `tlc.log`. Apply the installed `statechart` skill to the emitted model and config to read the reachable states or shortest counterexample. In a registration trace, child index `3 * node + a` denotes left declaration, right declaration or snapshot for `a = 1, 2, 3`. A forwarding trace gives the one-based index into the `calls` array. Follow that exact sequence in the real probe. A compiler or dependency failure prevents a model verdict.

## Maintain

The model was matched to product commit `af6e52a573fa7637075824364e628caf110590e9`. Registration uses `src/Zendiator/Configuration/ZendiatorConfiguration.cs` and `ZendiatorConfigurationSnapshot.cs`. Forwarding uses `RequestUnionBinding.Bind` in `src/Zendiator.SourceGenerator/Analysis/Configuration`, the empty guard in `src/Zendiator/Dispatch`, and the typed async dispatch generated for the two probe handlers. Review changes to those paths, the generator and documented public behavior since this commit before moving the sync point.

Use `maintain-formal-verification-skill` when the implementation or promise changes. Run the existing model first. Reproduce a failing path in the real code and distinguish a changed public promise, model drift and a product defect. On a disposable checkout, permit the second duplicate request-union declaration to reach the list and verify that `Registration` fails. Restore the bytes. Separately replace the forwarded caller token by `default` in the generated case arm and verify that `Forwarding` fails. Restore and rerun. Keep the original logs and concrete traces. Have an independent reviewer apply the installed `no-comments` skill to changed model, driver, probe and representative generated code. Record that result separately from the model verdict.
