---
name: verify-zendiator-formal
description: Check named request-union registration and forwarding, plus generated Stream ownership, early stop, failures and cancellation against bounded implementation observations for Zendiator releases.
---

# Verify request unions and Stream ownership

Use this check when changing `ZendiatorConfiguration.RequestUnion`, `Snapshot`, `GetFingerprint`, `RequestUnionBinding`, `ZendiatorRequestUnionGuard`, the generated typed `SendAsync` route or its cancellation and hook behavior. The [public contract inventory](coverage.md) identifies the other package-consumer checks. Use the companion [verify-zendiator](../verify-zendiator/SKILL.md) for those journeys.

Run the Stream check after changes to `StreamCursorState.TryStart`, `DisposeAsync`, `CloseMove`, `BeginClose`, linked-token cleanup or the generator's Stream cursor, upstream lease, sink and cleanup emitters. Both models run by default. Use `--model stream` or `--model union` for a focused change.

The probe compiles the actual generator and runtime or reads their assemblies from a digest-pinned release feed. It records public calls before the independent TLA+ specification sees them. TLC checks all 120 nonempty registration prefixes of length at most four and all 36 dispatch combinations. The request-union model contains 157 reachable states including its initial state.

| Property | Product evidence and effect |
| --- | --- |
| `InputCoverage` | Two distinct union registrations and a snapshot generate a ternary tree. Every dispatch input occurs exactly once in the domain of the observations. |
| `Registration` | Run the actual `RequestUnion<TUnion>()` and `Snapshot()`. A second declaration of the same type and every operation after the first snapshot throw. The public fingerprint distinguishes four declared sets and is independent of declaration order. |
| `Forwarding` | The generated facade receives an empty union, a reference case, or a zero-valued struct case. Empty throws `ArgumentException` with parameter `request`, including with a cancelled token. A pre-cancelled valid case reports that token. Otherwise exactly the selected hook and typed handler see the original token and transformed payload. The caller observes the returned value or original exception and whether the operation was pending. |

The three token inputs are default, live and pre-cancelled. The four handler behaviors are immediate success/fault and pending success/fault. Each call uses a fresh DI scope. The producer is completed explicitly after the caller has observed `IsCompleted`. Registration is sequential. The model assumes a conforming C# 15 compiler, CLR, DI provider and single consumption of each `ValueTask`. Its equivalence of public fingerprints uses SHA-256 of the original strings. The probe retains the strings and ordered callbacks in `observations.json`.

## Stream properties

`StreamProbe.cs` registers an actual five-wrapper typed source. Four borrowed pass-through stages and one owned outer session surround a leaf cursor that records each open, move and disposal, including duplicate disposals. Public `StreamAsync` and `StreamSource(...).ConsumeAsync` run in fresh scopes. The consumer stops after one item by leaving enumeration or returning false. Two items followed by EOF exercise full enumeration.

`StreamClose.tla` checks every event prefix for 80 traces, with 968 reachable states in the synchronized product revision. The Cartesian domain contains two APIs, ten termination cases, an inline or deliberately suspended first move, and successful or throwing upstream cleanup.

| Property | Observable contract |
| --- | --- |
| `StreamInputs` | All combinations of unopened, pre-cancelled, empty, full, early stop, open fault, move fault, caller cancellation after an item, cancellation inside the next upstream move, and cancellation as the consumer accepts the stop are represented. |
| `Ownership` | Opening happens after the public source/enumerator is obtained. An acquired leaf closes once before the owned session releases; a failed leaf open releases the session only. Repeated sequential disposal acquires and releases nothing further. No move or item follows upstream close. |
| `Termination` | Verify the five-stage opening order, item prefix, number of upstream moves, original error identity, exact single cancellation token and cleanup-error precedence. A stop already accepted by the sink stays successful unless cleanup fails. |

Each case has one enumeration/consumption, one upstream leaf, an owned session, a single token source and at most two items. Only the first upstream move may suspend; it resumes through a test-controlled completion. Consumers await each operation. The two cancellation sites and the stop decision are deterministic observation points; the model makes no claim about arbitrary thread interleavings, linked-token combinations, concurrent disposal joins, retained aliases, reopening, borrowed-service disposal or AOT code generation. Those boundaries are covered separately in the inventory. A repeat after a synchronous cleanup fault is checked for no further releases; the model permits success or the original cleanup exception on that repeat.

## Run

Use Python 3.10 or newer, the .NET 11 SDK selected by the adjacent `global.json`, Java and the TLA+ tools 1.7.4 `tla2tools.jar` (TLC2 reports version 2.19) with SHA-256 `936a262061c914694dfd669a543be24573c45d5aa0ff20a8b96b23d01e050e88`. Set `JAVA_HOME` or put Java on PATH. Set `TLA2TOOLS` to that JAR, or use the installed copy under `~/.agents/tools/tlc-1.7.4/`. From the repository root, use a new output directory outside the checkout. The program uses the installed `rtk-dotnet-verify` build wrapper when available and keeps the same-run MSBuild log.

~~~powershell
python -I -B .agents/skills/verify-zendiator-formal/verify.py --out ../formal-source
~~~

For a release, obtain the feed directory, manifest digest and source commit from the release owner. Use those three values as `$feed`, `$manifestSha` and `$sourceCommit`. Run on the integrated checkout. The verifier checks the manifest digest, its C# file inventory and the three archive hashes and nuspec commits. It compiles against the exact two runtime contract DLLs and loads the packaged generator as an analyzer. The separately inventoried CodeFix DLL has its own behavioral check in the companion skill.

~~~powershell
python -I -B .agents/skills/verify-zendiator-formal/verify.py --packages $feed --manifest-sha256 $manifestSha --source-commit $sourceCommit --out ../formal-packages
~~~

Inspect `verification.json`, `msbuild.log` and the emitted generator files. The `union/` and `stream/` directories retain their respective `observations.json`, TLA+ inputs and `tlc.log`. Apply the installed `statechart` skill to each emitted model and config to read the reachable states or shortest counterexample. In a registration trace, child index `3 * node + a` denotes left declaration, right declaration or snapshot for `a = 1, 2, 3`. A forwarding trace gives the one-based index into the `calls` array. For Stream, inspect the one-based `caseId` and the first `pos` events. Follow that sequence in the real probe. A compiler or dependency failure prevents a model verdict.

## Maintain

Both models were matched to product commit `af6e52a573fa7637075824364e628caf110590e9`. Registration uses `src/Zendiator/Configuration/ZendiatorConfiguration.cs` and `ZendiatorConfigurationSnapshot.cs`. Forwarding uses `RequestUnionBinding.Bind` in `src/Zendiator.SourceGenerator/Analysis/Configuration`, the empty guard in `src/Zendiator/Dispatch`, and the typed async dispatch generated for the two probe handlers. Review changes to those paths, the generator and documented public behavior since this commit before moving the sync point.

The Stream checks use the same product revision. `src/Zendiator/Streaming/StreamCursorState.cs` claims moves, starts a close, disposes the linked token and publishes errors. `CanonicalStreamFallbackEmitter.EmitCleanup` emits the actual upstream disposal and reverse session cleanup; the Stream identity-lease and struct-upstream emitters connect the five stages. On an isolated checkout, suppress the generated upstream disposal, then separately dispose the captured source twice. Confirm a concrete `Ownership` violation for each, restore the original bytes and re-run. Review changed propagation against `Termination` as well.

Use `maintain-formal-verification-skill` when the implementation or promise changes. Run the existing model first. Reproduce a failing path in the real code and distinguish a changed public promise, model drift and a product defect. On a disposable checkout, permit the second duplicate request-union declaration to reach the list and verify that `Registration` fails. Restore the bytes. Separately replace the forwarded caller token by `default` in the generated case arm and verify that `Forwarding` fails. Restore and rerun. Keep the original logs and concrete traces. Have an independent reviewer apply the installed `no-comments` skill to changed model, driver, probe and representative generated code. Record that result separately from the model verdict.
