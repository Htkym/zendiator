# Named request and response Unions

Consumers register a C# 15 request Union in a named composition. Each declared case dispatches through its concrete typed route and the result can itself be a response Union.

## Sub-features

- `union-source` compiles a source-defined request Union and dispatches every case.
- `union-metadata` consumes reference and implementation assemblies, including alias-only support.
- `union-negative` checks empty and invalid requests and rejects unsupported configurations.
- `union-native` executes a supported .NET 11 app for each applicable Windows x64 Native AOT consumer.

## How to get to it (user POV)

Follow the [request Union sample](../../../../samples/Zendiator.Sample.RequestUnions/README.md). Register `RequestUnion<TUnion>()` through [ZendiatorConfiguration](../../../../src/Zendiator/Configuration/ZendiatorConfiguration.cs), then call and await the generated `SendAsync`. The generator binds cases through [RequestUnionBinding](../../../../src/Zendiator.SourceGenerator/Analysis/Configuration/RequestUnionBinding.cs), and [the runtime guard](../../../../src/Zendiator/Dispatch/ZendiatorRequestUnionGuard.cs) handles empty inputs.

## Driving it with PowerShell

Preconditions: SDK 11.0.100, the matching pinned packages and the script's Union support dependency. For Native AOT, use the Windows C++ toolchain.

- Run `& $skill -Mode Drive @inputs @run -Cases union -NativeAot`. [Request Union package smoke](../../../../scripts/request-union-package-smoke-test.ps1) compiles both contract targets and their consumers using the source, metadata and alias paths. It checks typed routes, emitted case lists, cancellation, and response values.
- Require `PASSED global and extern-only support build` and `REQUEST-UNION DIAGNOSTICS ALL-OK`. The script checks rejection diagnostics and dispatch source stability. The native run executes the supported net11.0 consumer.

## Gotchas

The Union compiler is selected by the sample's local `global.json`. Package verification records SDK and target separately. Case shape, missing or ambiguous typed routes, and invalid default values have distinct failure evidence.
