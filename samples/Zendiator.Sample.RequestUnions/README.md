# Request and response unions

This file-based .NET 11 app uses C# 15 unions with Zendiator 2.0.0. It sends two request types through one `SendAsync` overload. Both handlers return a `RegistrationOutcome`.

- `ScanHandlers<App>()` discovers the two `[Handler]` classes. `RequestUnion<RegistrationRequest>()` groups their request types.
- `TrimImportedName` normalizes imported names. `RequireName` checks both request types through their shared `IRegistration` contract.
- For a blank name, the generated pipeline returns a `ValidationError` before calling the handler. For a valid name, the handler creates a `HouseholdId`.

The request cases must be disjoint and share a return type. Sending an empty request union throws `ArgumentException`.

## Run the example

With the .NET 11 SDK and both packages available on your feed, run `dotnet run Program.cs` from this directory. Expect one generated household ID and two `Name must not be empty.` validation results.

To try a local build, create a `NuGet.Config` that maps `Zendiator` and `Zendiator.Abstractions` to your local NuGet feed. Restore into a fresh packages directory and reuse it through the build and run.

```powershell
$env:NUGET_PACKAGES = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString())
dotnet restore Program.cs --configfile ./NuGet.Config
dotnet build Program.cs -c Release --no-restore
dotnet run Program.cs -c Release --no-build
```
