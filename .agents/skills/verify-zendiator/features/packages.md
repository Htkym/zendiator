# Zendiator 2.1 packages and deployment

Use the six NuGet packages, two symbol archives and matching manifest checked by [Verify-ReleasePackages](../../../../scripts/Verify-ReleasePackages.ps1). The release check compares each packaged README with `src/<package ID>/README.md`. Use the [package list](../../../../README.md#nuget-packages) to select the consumer. Only product packages may resolve from the local feed.

Run `& $skill -Mode Drive @inputs @run -Cases packages -NativeAot`.

- [Package smoke](../../../../scripts/package-smoke-test.ps1) compiles an external consumer through PackageReference. Check default and named registration, middleware and a value-type request with generic middleware. For both `net10.0` and `net11.0`, check the host dependency manifest for the matching package assets and require managed and native success messages.
- [AOT matrix](../../../../scripts/aot-matrix-test.ps1) checks generated and published applications on the current host. Verify the output for each row and retain the matrix evidence. A successful publish alone cannot establish that the native executable works.
- [Compatible release](../../../../scripts/Pack-CompatibleRelease.ps1) checks patch compatibility and rejects incompatible major or minor versions. It checks the previous API and old consumers for same-major releases.

Run [the adapters case](adapters.md) separately to cover the packaged HTTP and test integrations. Check each operating system on its own host.
