---
name: verify-zendiator-formal
description: Compare generated request-union registration, forwarding and stream ownership with bounded TLA+ specifications.
---

# Verify request unions and stream ownership

Run after changes to `Discovery`, `UnionDiscovery`, `Fusion`, dispatch, the pooled cursor or its generator. [Coverage](coverage.md) distinguishes these observations from the [package journeys](../verify-zendiator/SKILL.md).

## Registration and forwarding

`Probe.cs` compiles a real C# 15 consumer for every nonempty prefix of up to four calls. The actions declare Left, declare Right or scan the assembly. The old v1 snapshot and fingerprint operations disappeared in v2. Inspect the sorted set of public typed overloads on the generated interface instead. An explicitly registered handler always supplies routes A and B. Only a scan can add route C. A duplicate union must report ZEN2000 and suppress the invalid composition. A repeated scan is idempotent.

```mermaid
stateDiagram-v2
    [*] --> Requests
    Requests --> Left : add Left
    Requests --> Right : add Right
    Left --> Both : add Right
    Right --> Both : add Left
    Left --> Rejected : add Left
    Right --> Rejected : add Right
    Both --> Rejected : add either
    Rejected --> Rejected : any call
    note right of Requests
        Scanning adds C once to each valid set.
        Each path ends after four calls or earlier.
    end note
```

TLC checks 120 registration prefixes and 36 forwarding observations. Child index `3 * node + a` encodes left, right and scan for a = 1, 2, 3. For a dispatch counterexample, look up the one-based call index in `union/observations.json`.

| Invariant | Observable result |
| --- | --- |
| InputCoverage | All prefixes and all combinations of form, token and completion mode exist. |
| Registration | The overload set matches the declarations, independent of their order. Rejection persists after a duplicate. |
| Forwarding | An empty union throws an ArgumentException for request, even with a cancelled token. Cancellation wins before the first hook for a valid case. A reference or zero-valued struct case otherwise reaches exactly its hook and handler with the original token, transformed payload and expected completion or exception. |

The caller checks for pending completion before releasing deferred success or failure. Every call uses a new scope and consumes its ValueTask once.

## Stream properties

`StreamProbe.cs` runs a typed source, four pass-through middleware stages and an outer async-disposable state. It uses both `StreamAsync` and `StreamSource(...).ConsumeAsync`. The leaf records acquisition, moves and disposal, including duplicate disposal.

| Invariant | Observable result |
| --- | --- |
| StreamInputs | Two APIs, ten flows, inline or suspended first move, normal or throwing upstream cleanup produce 80 traces. |
| Ownership | Acquire lazily, release the leaf once before the session and release only acquired state when opening fails. A second sequential disposal must release nothing. |
| Termination | Match opening order, move count, item prefix, token and exception identity, and cleanup precedence. An accepted stop succeeds unless cleanup fails. |

Look up `caseId` and the first `pos` events of a counterexample. The model covers unopened, pre-cancelled, empty, full, early stop, open and move faults, cancellation after one item, during the next move or when accepting a stop. It bounds the stream to two items, a single token and a single controlled suspension. Test arbitrary interleavings, two-token registration, concurrent disposal and pool reuse in the runtime suites.

## Run

Use Python 3.10+, the SDK selected by the adjacent global.json, Java and the TLA+ 1.7.4 tools. Set `JAVA_HOME` or put Java on PATH. Set `TLA2TOOLS` to the JAR with SHA-256 `936a262061c914694dfd669a543be24573c45d5aa0ff20a8b96b23d01e050e88`. The default location is `~/.agents/tools/tlc-1.7.4/tla2tools.jar`. Use a fresh directory outside the checkout for each run.

```powershell
python -I -B .agents/skills/verify-zendiator-formal/verify.py --out ../formal-source
python -I -B .agents/skills/verify-zendiator-formal/verify.py --packages $feed --manifest-sha256 $manifestSha --source-commit $sourceCommit --out ../formal-packages
```

Add `--model stream` or `--model union` for a focused check. The packaged run verifies the manifest digest, package input inventory, five archive hashes and repository commits. It uses the extracted runtime, abstractions and generator. The companion skill drives the adapters and the CodeFix provider.

Inspect `verification.json`, `msbuild.log`, the generated sources, raw observations and each `tlc.log`. A build or dependency failure leaves the model unverified.

## Maintain

Keep the specification independent of the extraction code. Reproduce counterexamples through the real consumer. Retain the original logs and record the behavior change before updating any promise. In a disposable checkout, allow a duplicate registration, drop the caller token from a forwarding arm, skip a leaf disposal and duplicate a release in separate runs. Require the corresponding Registration, Forwarding or Ownership violation. Restore and rerun the unchanged product. Review changed propagation against Termination and review representative generated C# alongside the models and probes.
