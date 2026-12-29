# Zendiator 2.2 request and response unions

[All samples](../README.md) · [Union guide](../../docs/unions.md) · [日本語](../../docs/unions.ja.md)

[Program.cs](Program.cs) is a file-based .NET 11 app. It references `Zendiator` 2.2.0 and uses C# 15 unions to send a registration or import through the same `SendAsync` overload.

For a request type generated from registrations on .NET 10 or 11, see [`GenerateRequestUnion`](../../docs/unions.md#generate-a-request-union-from-registrations).

## Run the sample

With the .NET 11 SDK and the packages on your configured feed, run `dotnet run Program.cs` from this directory.

To use the [local feed setup](../README.md#restore-from-a-local-feed), run these commands from the repository root in the same PowerShell session. The configuration path must be absolute.

```powershell
$example = 'samples/Zendiator.Sample.RequestUnions/Program.cs'
dotnet restore $example --configfile $config
dotnet build $example -c Release --no-restore
dotnet run $example -c Release --no-build
```

Expect three lines. The household ID changes on each run.

```text
Registered household <guid>
Name: Name must not be empty.
Name: Name must not be empty.
```

## Follow the three requests

`ScanHandlers<App>()` finds both handler classes. `RequestUnion<RegistrationRequest>()` adds an overload for the two disjoint request types. Each route returns `RegistrationOutcome`.

| Input | Route and result |
| --- | --- |
| `RegisterHousehold("Ada")` | `RequireName` accepts the name. The handler creates a `HouseholdId`. |
| `RegisterHousehold("   ")` | `RequireName` returns `ValidationError` before the handler runs. |
| `ImportHousehold(" ")` | `TrimImportedName` removes whitespace. `RequireName` rejects the empty string. |

To exercise the second success path, change the import input to `" Ada "`. The import handler receives `"Ada"`. Passing an uninitialized request union throws `ArgumentException` before any stage runs.
