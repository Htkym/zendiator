# Zendiator.CodeFixes 2.2

This optional Roslyn package fixes Zendiator registration, response unions and subscription ownership in your editor. It also includes the MediatR migration analyzer. Add the package as a private development dependency in each project where you want the actions.

```xml
<ItemGroup>
  <PackageReference Include="Zendiator" Version="2.2.0" />
  <PackageReference Include="Zendiator.CodeFixes" Version="2.2.0" PrivateAssets="all" />
</ItemGroup>
```

## Choose a code action

Open the diagnostic in your editor and review the proposed edit.

| Diagnostic | Code action | What changes |
| --- | --- | --- |
| `ZEN0035` | **Add Handler attribute** | Marks the handler selected by `AddHandler<T>()`. Use project or solution scope for declarations in other files. |
| `ZEN2001` | **Generate handler for …**, **Register …** or **Scan handlers in …** | Reuses a matching handler or creates a skeleton. The action follows `AddModule<T>()` and updates the calling composition. |
| `ZEN2002` | **Migrate to Zendiator v2** | Migrates the old DI import and supported middleware. Fix All can update the solution. |
| `ZEN2010` | **Add … to …** | Adds the missing short-circuit case to a local C# 15 response `union`. Review switches over the response after applying the fix. |
| `ZEN2030` | **Dispose subscription with using var** | Keeps a subscription until the enclosing block exits. Store the handle yourself for a longer lifetime. |

For `ZEN0035` and `ZEN2001`, **Fix All** can target a document, project or solution. A missing route needs one matching registration and an unambiguous handler choice. The action can mark a matching static `Handle` or `HandleAsync` method. If a local scan would also select unrelated handlers, review the registration manually. Replace each generated `NotImplementedException` before running the application.

## Migrate MediatR handlers

Choose **Migrate MediatR to Zendiator** on the informational ZEN2003 diagnostic. Fix All can update a document, project or solution. Check custom registrations, erased request types and stored delegates before removing MediatR. See the [migration guide](https://github.com/Htkym/zendiator/blob/main/docs/migrating-from-mediatr.md).

## Review a 1.x migration

The migration covers recognized lifecycle hooks, stream filters and maps, send wrappers and pipeline behaviors. It also handles stream middleware that validates the request and forwards `next.OpenAsync(request, token)` unchanged.

Port custom cursor ownership, changes to tokens or requests in stream wrappers, and session factories manually. Select the converted stages with `UseMiddleware<T>()` or `[UseMiddleware<T>]`. Rebuild and check the resulting order in the execution plan.

[Upgrade guide](https://github.com/Htkym/zendiator/blob/main/docs/upgrading.md) · [Diagnostics and execution plans](https://github.com/Htkym/zendiator/blob/main/docs/diagnostics/configuration.md)
