# Packages and deployment

Use the five archives and matching manifest produced by [Verify-ReleasePackages](../../../../scripts/Verify-ReleasePackages.ps1). [Install](../../../../README.md#install) identifies which packages an application needs. Only product packages may resolve from the local feed.

Run `& $skill -Mode Drive @inputs @run -Cases packages -NativeAot`.

- [Package smoke](../../../../scripts/package-smoke-test.ps1) compiles an external consumer through PackageReference. Check default and named registration, middleware and a value-type request with generic middleware. Require both managed and native success messages.
- [AOT matrix](../../../../scripts/aot-matrix-test.ps1) checks generated and published applications on the current host. Verify the output for each row and retain the matrix evidence. A successful publish alone cannot establish that the native executable works.
- [Compatible release](../../../../scripts/Pack-CompatibleRelease.ps1) checks patch compatibility and rejects incompatible major or minor versions. It checks the previous API and old consumers for same-major releases.

Run [the adapters case](adapters.md) separately to cover the packaged HTTP and test integrations. Check each operating system on its own host.
