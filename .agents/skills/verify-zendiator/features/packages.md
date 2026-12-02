# Packages and deployment

An application restores the matching runtime, contract and optional CodeFix packages through ordinary NuGet configuration. Build assets supply the generator, version check and interceptor settings.

## Sub-features

- `packages-split` uses Abstractions-only projects and a host referencing the main package.
- `packages-analyzers` exercises installed build assets and observable lifetime warnings.
- `packages-native` uses DI and assembly-attribute registration in Windows x64 Native AOT applications.

## How to get to it (user POV)

Use `PackageReference` as shown in [Install](../../../../README.md#install) and the [upgrade guide](../../../../docs/upgrading.md). The [runtime project](../../../../src/Zendiator/Zendiator.csproj) packs the generator, its [props](../../../../src/Zendiator/buildTransitive/Zendiator.props) activate interceptors, and [Abstractions targets](../../../../src/Zendiator.Abstractions/buildTransitive/Zendiator.Abstractions.targets) check aligned versions. The [CodeFix project](../../../../src/Zendiator.CodeFixes/Zendiator.CodeFixes.csproj) supplies the optional analyzer asset.

## Driving it with PowerShell

Preconditions: the three pinned packages and a fresh run binding. Native AOT requires win-x64 and the Windows C++ toolchain.

- Run `& $skill -Mode Drive @inputs @run -Cases packages -NativeAot`. [Package smoke](../../../../scripts/package-smoke-test.ps1) builds and runs the split consumer, inspects its runtime dependencies for analyzer leakage, and compiles the negative lifetime cases with their expected ZEN0021–ZEN0023 warnings.
- The same invocation runs the [Native AOT matrix](../../../../scripts/aot-matrix-test.ps1). Require the independently compiled native DI and assembly-attribute executables to return their expected results. Retain the matrix logs and executable output.

## Gotchas

Use one package version across the solution. Repeat restore from a fresh cache when the package digest changes. Native results identify the tested RID. See the [deployment boundaries](../../../../docs/release/known-limitations.md#native-aot-and-dispatch-boundaries).
