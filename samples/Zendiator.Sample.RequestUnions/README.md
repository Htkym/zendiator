# Named request unions

The .NET 11 and C# 15 sample sends a reference-type request and a struct request through one typed `SendAsync` overload. Each case uses its own handler and returns the same named `RegistrationOutcome` union. `ImportHousehold` also runs the `TrimImportedName` hook before its handler.

Declare `RequestUnion<TUnion>()` in the named `AddZendiator<TComposition>` configuration. Register a typed async route for each public, nonnullable case in that composition. The cases must be disjoint and share a return type. Call `await mediator.SendAsync(request)` with the union value. Sending an empty union throws `ArgumentException`.

From this directory, run `dotnet run Program.cs` with the .NET 11 SDK. To try local 1.1.0 packages, restore against an isolated NuGet configuration for `Zendiator` and `Zendiator.Abstractions` and use a fresh packages directory.

```powershell
dotnet restore Program.cs --configfile <NuGet.Config> --packages <empty-packages-directory>
dotnet build Program.cs --no-restore
dotnet run Program.cs --no-restore
```
