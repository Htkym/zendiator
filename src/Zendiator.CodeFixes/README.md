# Zendiator.CodeFixes 2.1

This optional Roslyn package adds C# code actions for Zendiator 2.1 registration and migration. The generator supplies the routing diagnostics. The CodeFixes package includes the MediatR analyzer. Add the code fixes as a private development dependency in each project where you want the actions.

```xml
<ItemGroup>
  <PackageReference Include="Zendiator" Version="2.1.0" />
  <PackageReference Include="Zendiator.CodeFixes" Version="2.1.0" PrivateAssets="all" />
</ItemGroup>
```

## Choose a code action

Open the diagnostic in your editor and review the proposed edit.

| Diagnostic | Code action | What changes |
| --- | --- | --- |
| `ZEN0035` | **Add Handler attribute** | Marks the class selected by `AddHandler<T>()`. Fix All covers the current document. |
| `ZEN2001` | **Generate handler for …** or **Register …** | Creates a skeleton or selects an existing handler. The action adds an explicit registration where needed. |
| `ZEN2002` | **Migrate to Zendiator v2** | Migrates the old DI import and supported middleware. Fix All can update the solution. |

A missing route needs an editable project, one matching registration and an unambiguous handler choice. Replace the generated `NotImplementedException` before running the application. If several handlers could match, choose the correct one with `AddHandler<T>()`.

## Migrate MediatR handlers

Choose **Migrate MediatR to Zendiator** on the informational ZEN2003 diagnostic. Fix All can update a document, project or solution. Check custom registrations, erased request types and stored delegates before removing MediatR. See the [migration guide](https://github.com/Htkym/zendiator/blob/main/docs/migrating-from-mediatr.md).

## Review a 1.x migration

The migration covers recognized lifecycle hooks, stream filters and maps, send wrappers and pipeline behaviors. It also handles stream middleware that validates the request and forwards `next.OpenAsync(request, token)` unchanged.

Port custom cursor ownership, changes to tokens or requests in stream wrappers, and session factories manually. Select the converted stages with `UseMiddleware<T>()` or `[UseMiddleware<T>]`. Rebuild and check the resulting order in the execution plan.

[Upgrade guide](https://github.com/Htkym/zendiator/blob/main/docs/upgrading.md) · [Diagnostics and execution plans](https://github.com/Htkym/zendiator/blob/main/docs/diagnostics/configuration.md)
