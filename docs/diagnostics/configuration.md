# Registration and generated diagnostics

The generator reads direct `services.AddZendiator(...)` or `services.AddZendiator<TModule>(...)` calls. Keep registrations inside the lambda, with one unconditional call or assignment per statement. Both forms use the same pipeline. The package enables the `Zendiator.Generated.Interceptors` namespace. Preserve it if you supply your own InterceptorsNamespaces property.

| ID | Meaning | Next step |
| --- | --- | --- |
| [ZEN0035](ZEN0035.md) | An explicitly selected handler lacks its attribute. | Add `[Handler]` or apply the code action. |
| ZEN2000 | The generator cannot compose the requested routes. | Check the indicated call, duplicate handlers, middleware method shape and generic constraints. Give each named composition a consistent configuration. |
| ZEN2001 | The generated mediator has no typed route for this call. | Check the selected module and contracts. Add a handler or use the skeleton action, implement the method and register it. |
| ZEN2002 | An obsolete import or a supported v1 middleware contract can be migrated. | Review the edit or use Fix All for the solution. Rebuild and check the [migration guide](../upgrading.md). |
| ZEN2010 | A middleware short-circuits with a case missing from the response union. | Add the exact case to the union, narrow the predicate or change the returned type. |
| ZEN2100 | An informational diagnostic describes a generated route and its stages. | Inspect the plan to confirm order and lifetime. |

Install `Zendiator.CodeFixes` as a private development dependency for the code actions. The compiler diagnostics come with the generator.

## Execution plan

Add `[ZendiatorComposition(EmitExecutionPlan = true)]` to a marker or enable the property in the registration project.

```xml
<PropertyGroup>
  <ZendiatorEmitExecutionPlan>true</ZendiatorEmitExecutionPlan>
</PropertyGroup>
```

A package build writes `obj/ZendiatorPlan.md` with a route table and Mermaid flowchart. A marker selects one composition. The property applies to all compositions. Lifetime labels describe the generator's choices. Explicit DI registrations can override them.

For full generated C# inspection, set `EmitCompilerGeneratedFiles` to true and use a dedicated `CompilerGeneratedFilesOutputPath`. Generated sources in that directory must stay out of the project's compile glob. Clean the directory after changing the output path.

## Opt-in pooled producers

| ID | Check |
| --- | --- |
| ZEN0040 | Use a supported producer declaration and return type. |
| ZEN0041 | Check the supported method body and direct call sites. |
| ZEN0042 | Check framework support, generated helper names and binding. |

See the [producer guide](../pooled-producer.md) before changing the declaration or removing the attribute. The automatic iterator optimization has a separate fallback to the original enumerator.
