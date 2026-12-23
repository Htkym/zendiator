# Run the Zendiator 2.0 samples

[First request](../docs/getting-started.md) · [日本語の入門ガイド](../docs/getting-started.ja.md) · [Registration reference](../docs/dispatch.md)

Run the commands from the repository root. The checkout selects a .NET 11 SDK. Install the .NET 10 runtime for the `net10.0` applications.

## Build from the checkout

These applications use project references by default. They work before the 2.0.0 packages reach a public feed.

```sh
dotnet run -c Release --project samples/Zendiator.Sample.Host
dotnet run -c Release --project samples/Zendiator.Sample.Api -- --verify
```

| Application | What to look for |
| --- | --- |
| [Host](Zendiator.Sample.Host/Program.cs) | The [contracts](Zendiator.Sample.Contracts/Messages/) and [handlers](Zendiator.Sample.Application/Handlers/) live in separate assemblies. Look for the same purge ID in the audit, cache invalidation and publication logs. |
| [Api](Zendiator.Sample.Api/Program.cs) | The order API checks outbox replay, 201, 400 and 403 responses, 1,004 activities and 1,004 measurements. Without `--verify` the server stays open. See the [HTTP guide](../docs/aspnetcore.md). |

## Run a package consumer

The next three projects reference `Zendiator` 2.0.0 through NuGet. Use a configured feed that contains the packages. To use a staged build, follow [Restore from a local feed](#restore-from-a-local-feed) first.

```sh
dotnet run -c Release --project samples/Zendiator.Sample.GettingStarted
dotnet run -c Release --project samples/Zendiator.Sample.GenericLookup
dotnet run -c Release --project samples/Zendiator.Sample.ComposedApp
```

| Application | Expected behavior |
| --- | --- |
| [GettingStarted](Zendiator.Sample.GettingStarted/Program.cs) | `Send` returns 42. The greeting is `Hello, Ada!`. The filtered stream contains 20 and 40. |
| [GenericLookup](Zendiator.Sample.GenericLookup/Program.cs) | The closed generic handlers return Keyboard, Ada and status 3. |
| [ComposedApp](Zendiator.Sample.ComposedApp/Program.cs) | A retry raises the read count to two. The cache hit leaves it there. `SendAll` returns 15 and 16. `SendAllAsync` returns 25 and 26. |
| [RequestUnions](Zendiator.Sample.RequestUnions/README.md) | The C# 15 file-based app prints a new household ID and two validation failures. Run it from its own directory. |

## Restore from a local feed

Use PowerShell 7 with the local archives under `artifacts/packages`. The following commands create an isolated package cache and route Zendiator package IDs to the local feed. Use a fresh terminal for this example.

```powershell
$work = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString('N')))
$env:NUGET_PACKAGES = Join-Path $work 'packages'
$config = Join-Path $work 'NuGet.Config'
./scripts/Write-PackageSmokeConfig.ps1 -Path $config -PackagesDir ./artifacts/packages
foreach ($name in 'GettingStarted', 'GenericLookup', 'ComposedApp') {
    $project = "samples/Zendiator.Sample.$name"
    dotnet restore $project --configfile $config
    if ($LASTEXITCODE) { throw "Restore failed for $name" }
    dotnet run --no-restore -c Release --project $project
    if ($LASTEXITCODE) { throw "Run failed for $name" }
}
```

The [file-based app](Zendiator.Sample.RequestUnions/README.md) can use the same `$config` and `NUGET_PACKAGES`. For a package-based Native AOT run on the current host, see [deployment checks](../docs/release/known-limitations.md#native-aot).
