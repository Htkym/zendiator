# Generated diagnostics and optional CodeFix

The installed generator reports unsupported configuration. Installing the optional CodeFix package enables a document-level action when the generator identifies a supported missing `[Handler]` marker.

## Sub-features

- `codefix-diagnostic` gets ZEN0035 from a real package-backed build.
- `codefix-apply` loads and applies the exported CodeFix, rebuilds and runs the edited document.
- `codefix-control` checks the same diagnostic ID for an unsupported cache setting and gets zero actions.

## How to get to it (user POV)

Add matching `Zendiator.CodeFixes` with `PrivateAssets="all"`. Build a project missing the marker described in the [ZEN0035 guide](../../../../docs/diagnostics/ZEN0035.md) and invoke **Add Handler attribute** in a Roslyn editor. The [provider](../../../../src/Zendiator.CodeFixes/MissingHandlerAttributeCodeFixProvider.cs) uses the reason and source location reported by the [generator](../../../../src/Zendiator.SourceGenerator/Diagnostics/MissingHandlerAttribute.cs).

## Driving it with PowerShell

Preconditions: pinned packages and the selected SDK's `dotnet-format` Roslyn Workspaces assemblies.

- Run `& $skill -Mode Drive @inputs @run -Cases codefix`. The [FixHost fixture](../fixtures/FixHost/FixProbe.cs) runs a real Roslyn workspace against MSBuild-resolved references. The inputs are derived from GettingStarted by removing its `AddNumbersHandler` marker or setting its composition cache mode to an invalid value. The baseline fixture comes from the package probe for candidate `290b7a5737f1d20e323444fd51481df0f79c44b5`, receipt SHA-256 `13a2ab17d7ffd1b5f7a504bc382518ae860e8498e05b9bd27124ebcc164d4da0`.
- Require the failing ZEN0035 build, the one attribute insertion, a successful generator rerun, and `Send: 42`, `SendAsync: Hello, Ada!` and `StreamAsync: 20, 40` from the corrected executable. Require zero CodeFix actions for the control. Record the input and edited files, compiler output, action JSON, actual load paths and DLL hashes in `codefix-provenance.json`.

## Gotchas

The headless workspace exercises the provider and its edit. Editor UI presentation and host versions outside the selected SDK have separate verification paths. Fix All supports the document scope. The action applies only to the supported missing-marker reason.
