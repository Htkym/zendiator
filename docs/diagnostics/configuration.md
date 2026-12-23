# Zendiator 2.0 compiler diagnostics and execution plans

[Registration](../dispatch.md) · [Code fixes](../../src/Zendiator.CodeFixes/README.md) · [Upgrade from 1.x](../upgrading.md)

The `Zendiator` package provides the source generator and diagnostics. Install `Zendiator.CodeFixes` with `PrivateAssets="all"` for the optional editor actions. A project with warnings as errors can also fail on `ZEN2002`.

| Diagnostic | Severity | Problem or output |
| --- | --- | --- |
| [ZEN0035](ZEN0035.md) | Error | An explicitly selected handler needs `[Handler]`. |
| [ZEN0040–ZEN0042](#opt-in-pooled-producers) | Error | A producer declaration, interception or generated binding is invalid. |
| [ZEN2000](#zen2000) | Error | The generator cannot build the selected routes. |
| [ZEN2001](#zen2001) | Error | The generated mediator has no matching typed overload. |
| [ZEN2002](#zen2002) | Warning | A Zendiator 1.x import or middleware declaration has a migration action. |
| [ZEN2010](#zen2010) | Error | The response cannot represent a validation failure. |
| [ZEN2100](#execution-plan) | Info | The execution plan describes a generated route. |

## ZEN2000

Read the message at the reported registration. Check the following conditions.

- Call `services.AddZendiator(...)` or `services.AddZendiator<TModule>(...)` directly. Use a lambda with unconditional registration calls and property assignments. A method group or a run-time branch cannot describe a new route.
- Give each composition a distinct generated namespace. Repeat the same handler and middleware selections at each registration for a given composition.
- Choose one handler for a single-result message. For multiple results, use `IMultiRequest<T>` or `ISyncMultiRequest<T>`.
- Give each generated service an accessible public constructor. Match middleware parameters to the request, result, state, configuration, error or token. Verify generic constraints and callback return types.
- Check that [union inputs](../unions.md) are disjoint and compatible. Use unique JSON discriminators and POST paths.

## ZEN2001

The analyzer found a call on a generated mediator with a concrete message but no corresponding typed route. Check the chosen `IZendiator`, the message contract and the handler assembly. An explicit selection suppresses the implicit scan of the calling assembly.

If the editor offers **Register …**, review the existing handler and the registration change. **Generate handler for …** creates a skeleton. Replace `NotImplementedException` with the intended behavior. For ambiguous choices, select the handler manually with `AddHandler<T>()`.

## ZEN2002

Review **Migrate to Zendiator v2** before applying **Fix All**. Replace `using Zendiator.DependencyInjection;` with `using Zendiator;`. Register the converted middleware and check its order. The [upgrade guide](../upgrading.md) covers custom stream wrappers and session factories.

## ZEN2010

A validation stage returned an error that the response union cannot hold. For example, if `Before` returns `ValidationFailed?`, include `ValidationFailed` in the result union. Alternatively, narrow the middleware predicate so it runs only on compatible requests. A stream has no response union for an early validation result. See the [working C# 15 example](../unions.md).

## Execution plan

To inspect one named composition, put `[ZendiatorComposition(EmitExecutionPlan = true)]` on its marker. To inspect all compositions, add this property to the project that calls `AddZendiator`.

```xml
<PropertyGroup>
  <ZendiatorEmitExecutionPlan>true</ZendiatorEmitExecutionPlan>
</PropertyGroup>
```

Run `dotnet build` with the package installed. Open `obj/ZendiatorPlan.md` under the project directory, or check your custom `BaseIntermediateOutputPath`. The plan contains a table and a Mermaid flowchart. The [first application](../getting-started.md) produces this row before the switch to a named registration.

| Route | Dispatch order |
| --- | --- |
| SendAsync Greet | TrimName (stateless singleton) → Greeting (stateless singleton) |

`ZEN2100` reports each route. The lifetime labels are the generator's choices. Existing DI registrations can override them. For the corresponding C# files, enable `EmitCompilerGeneratedFiles` and use a dedicated `CompilerGeneratedFilesOutputPath`. Remove stale generated files from any previous output path that the project still compiles.

If startup reports `Call AddZendiator directly with Zendiator source generation enabled.`, verify the `Zendiator` package reference in the calling project. Keep `Zendiator.Generated.Interceptors` in `InterceptorsNamespaces` if you override the package property.

## Opt-in pooled producers

| Diagnostic | What to check |
| --- | --- |
| `ZEN0040` | Producer declaration, return type and supported method body |
| `ZEN0041` | Every explicit call site and any references that escape as a delegate |
| `ZEN0042` | Framework support, generated name collisions and binding in the partial class |

The [producer guide](../pooled-producer.md) shows the opt-in helper. Ordinary [async iterators](../streaming.md#when-streams-allocate) fall back to their original enumerator when automatic conversion is unavailable.
