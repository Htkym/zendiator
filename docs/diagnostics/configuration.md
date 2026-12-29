# Zendiator 2.2 compiler diagnostics and execution plans

[日本語](configuration.ja.md) · [Registration](../dispatch.md) · [Code fixes](../../src/Zendiator.CodeFixes/README.md) · [Upgrade from 1.x](../upgrading.md)

The `Zendiator` package provides the source generator and diagnostics. Install `Zendiator.CodeFixes` with `PrivateAssets="all"` for the optional editor actions. A project with warnings as errors can also fail on `ZEN2002`, `ZEN2015` or `ZEN2030`.

| Diagnostic | Severity | Problem or output |
| --- | --- | --- |
| [ZEN0035](ZEN0035.md) | Error | An explicitly selected handler needs `[Handler]`. |
| [ZEN0040–ZEN0042](#opt-in-pooled-producers) | Error | A producer declaration, interception or generated binding is invalid. |
| [ZEN2000](#zen2000) | Error | The generator cannot build the selected routes. For [request unions](../unions.md), check for name collisions, overlapping cases and incompatible dispatch methods or return types. |
| [ZEN2001](#zen2001) | Error | The generated mediator has no matching typed overload. |
| [ZEN2002](#zen2002) | Warning | A Zendiator 1.x import or middleware declaration has a migration action. |
| ZEN2003 | Info | Install `Zendiator.CodeFixes` to [migrate MediatR](../migrating-from-mediatr.md). |
| [ZEN2010](#zen2010) | Error | The response cannot represent a validation failure. |
| ZEN2015 | Warning | Parallel notification branches share a scoped dependency. Use sequential delivery or mark a verified thread-safe type `[ThreadSafeScoped]`. |
| ZEN2016 | Error | An explicit singleton captures a scoped service. Align their lifetimes. |
| ZEN2020 | Error | A handler requires a pooled cursor, but the indicated iterator shape cannot be converted. |
| ZEN2030 | Warning | Dispose the subscription handle. An intentional `_ =` discard suppresses the warning. |
| [ZEN2100](#execution-plan) | Info | The execution plan describes a generated route. |

## ZEN2000

Read the message at the reported registration. Check the following conditions.

- Call `services.AddZendiator(...)` or `services.AddZendiator<TModule>(...)` directly. Use a lambda with unconditional registration calls and property assignments. A method group or a run-time branch cannot describe a new route.
- Give each composition a distinct generated namespace. Repeat the same handler and middleware selections at each registration for a given composition.
- Choose one handler for a single-result message. For multiple results, use `IMultiRequest<T>` or `ISyncMultiRequest<T>`.
- Give each generated service an accessible public constructor. Match middleware parameters to the request, result, state, configuration, error, token or [injected services](../pipelines.md#inject-a-callback-dependency). Verify generic constraints and callback return types.
- Check that [union inputs](../unions.md) are disjoint and compatible. Use unique JSON discriminators and HTTP method/path pairs. Check nested modules for cycles and verify that each cascade has a destination.

## ZEN2001

The analyzer found a call on a generated mediator with a concrete message but no corresponding typed route. Check the chosen `IZendiator`, the message contract and the handler assembly. An explicit selection suppresses the implicit scan of the calling assembly.

The editor can register an existing handler, mark a matching static `Handle` or `HandleAsync` method, or generate a skeleton. It follows `AddModule<T>()` to identify the calling composition. Replace each generated `NotImplementedException` before running the application.

For ZEN2001 and ZEN0035, **Fix All** supports a document, project or solution. Review ambiguous registrations manually. The editor can withhold a scan that would select unrelated handlers.

## ZEN2002

Review **Migrate to Zendiator v2** before applying **Fix All**. Replace `using Zendiator.DependencyInjection;` with `using Zendiator;`. Register the converted middleware and check its order. The [upgrade guide](../upgrading.md) covers custom stream wrappers and session factories.

## ZEN2010

A validation stage returned an error that the response union cannot hold. For example, if `Before` returns `ValidationFailed?`, include `ValidationFailed` in the result union. Alternatively, narrow the middleware predicate so it runs only on compatible requests. A stream has no response union for an early validation result. See the [working C# 15 example](../unions.md).

**Add … to …** adds the missing case to an editable, non-generic C# 15 response `union` in the same project. Review switches and HTTP responses after changing the union.

## Lifetime checks

The audit follows visible `AddScoped`, `AddTransient`, `AddSingleton` and corresponding `TryAdd` registrations on the same service collection. A `TryAdd` call leaves an earlier registration in place.

- **ZEN2015** points to a subscriber sharing a scoped dependency in a parallel route when its source is available. Check the other subscribers before choosing a delivery strategy.
- **ZEN2016** points to the effective singleton registration or declaration. Check its constructor dependencies for captured scoped services.
- **ZEN2030** offers **Dispose subscription with using var** on a standalone subscription call in a block or at the top level. Use it when the subscription should end with the enclosing block. For longer subscriptions, keep the handle on its owner and dispose it there.

## Execution plan

For route diagnostics on one composition, use `[ZendiatorComposition(EmitExecutionPlan = true)]` on its marker. To write a Markdown plan for all compositions, set this property in the project that calls `AddZendiator`.

```xml
<PropertyGroup>
  <ZendiatorEmitExecutionPlan>true</ZendiatorEmitExecutionPlan>
</PropertyGroup>
```

Run `dotnet build` with the package installed. Open `obj/ZendiatorPlan.md` under the project directory, or check your custom `BaseIntermediateOutputPath`. For multi-target projects, the first framework uses this path. Other frameworks use their own intermediate directories, such as `obj/Release/net11.0/`. The table and Mermaid diagram include HTTP routes, response codes and follow-up deliveries. The [first application](../getting-started.md) produces this row before the switch to a named registration.

| Route | Dispatch order | Optimization | HTTP | Cascaded |
| --- | --- | --- | --- | --- |
| SendAsync Greet | TrimName (stateless singleton) → Greeting (stateless singleton) | | | |

Look for `sync-split`, `fused-scoped`, `pooled-cursor`, `non-boxing-union` and `pubsub-bridge`. An `iterator-fallback` entry includes the reason. The audit uses known receiver registrations, constructor dependencies and visible DI registrations. It cannot infer arbitrary factory bodies, runtime strategy overrides or thread safety from behavior.

`ZEN2100` reports each route. The lifetime labels are the generator's choices. Existing DI registrations can override them. The plan setting also saves generated C# files. Use a separate `CompilerGeneratedFilesOutputPath` for each target framework if you override the default. Remove stale generated files from any previous output path that the project still compiles.

If startup reports `Call AddZendiator directly with Zendiator source generation enabled.`, verify the `Zendiator` package reference in the calling project. Keep `Zendiator.Generated.Interceptors` in `InterceptorsNamespaces` if you override the package property.

## Opt-in pooled producers

| Diagnostic | What to check |
| --- | --- |
| `ZEN0040` | Producer declaration, return type and supported method body |
| `ZEN0041` | Every explicit call site and any references that escape as a delegate |
| `ZEN0042` | Framework support, generated name collisions and binding in the partial class |

The [producer guide](../pooled-producer.md) shows the opt-in helper. Ordinary [async iterators](../streaming.md#when-streams-allocate) fall back to their original enumerator when automatic conversion is unavailable.
