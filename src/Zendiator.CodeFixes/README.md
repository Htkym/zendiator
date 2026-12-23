# Zendiator.CodeFixes

Install the optional code fixes in the project that calls `AddZendiator`. Match the Zendiator version.

```xml
<PackageReference Include="Zendiator.CodeFixes" Version="2.0.0" PrivateAssets="all" />
```

Open the diagnostic in your C# editor and select a fix.

| Diagnostic | Action | Result |
| --- | --- | --- |
| `ZEN0035` | Add Handler attribute | Marks the handler selected by `AddHandler<T>()`. Fix All covers the current document. |
| `ZEN2001` | Generate handler or Register | Creates a typed handler for a missing route or registers an existing implementation. Explicit selections gain an `AddHandler<T>()` call. |
| `ZEN2002` | Migrate to Zendiator v2 | Updates v1 imports, lifecycle hooks, stream filters and maps, send wrappers and pipeline behaviors. Fix All covers the entire solution. |

Replace the generated handler's `NotImplementedException` with your implementation before running the application.
For a missing route, the fix needs an editable project with one matching registration and an unambiguous handler choice.

After a v1 upgrade, review the converted middleware and register it with `UseMiddleware<T>()` or `[UseMiddleware<T>]`.
The fix converts stream middleware that validates a request and returns `next.OpenAsync(request, token)` unchanged.
Migrate custom cursor ownership, token or request replacement, and session factories manually.
