# Named request unions

The .NET 11 sample sends a reference-type request and a struct request through one typed `SendAsync` overload. Each case uses its own handler and pipeline and returns the same named `RegistrationOutcome` union.

Declare `RequestUnion<TUnion>()` in the named `AddZendiator<TComposition>` configuration. Register a typed async route for each public, nonnullable case in that composition. The cases must be disjoint and share a return type. Sending an empty union throws `ArgumentException`.

From this directory, restore against an isolated NuGet configuration that points `Zendiator` and `Zendiator.Abstractions` to locally packed packages from this checkout. The sample pins 1.0.1, so use a fresh packages directory to resolve the candidate packages.

```powershell
dotnet restore Program.cs --configfile <NuGet.Config> --packages <empty-packages-directory>
dotnet build Program.cs --no-restore
dotnet run Program.cs --no-restore
```
