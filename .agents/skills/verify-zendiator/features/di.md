# Registration, lifetime and notification

Applications register handlers with Microsoft DI and get their generated mediator from the scope. Multiple assemblies and independently generated compositions can coexist in the same host. Notifications use the discovered subscriber set.

## Sub-features

- `di-composition` exercises non-generic assembly discovery, named registration and independent project references.
- `di-scope` exercises a scoped handler and explicit eager and first-call dependency capture.
- `di-publish` publishes from the discovered mediator and observes ordered side effects.
- `di-invalid` reaches an application validation failure and a missing DI dependency.

## How to get to it (user POV)

Use [AddZendiator](../../../../src/Zendiator/DependencyInjection/ZendiatorServiceCollectionExtensions.cs) and [ZendiatorConfiguration](../../../../src/Zendiator/Configuration/ZendiatorConfiguration.cs), then resolve the generated mediator through the scope. Set composition and lifetime choices through [ZendiatorCompositionAttribute](../../../../src/Zendiator.Abstractions/Configuration/ZendiatorCompositionAttribute.cs). Implement [INotificationHandler](../../../../src/Zendiator.Abstractions/Notifications/INotificationHandler.cs) to subscribe. See [Send and publish](../../../../docs/getting-started.md#send-a-request-and-publish-a-notification).

## Driving it with PowerShell

Preconditions: the pinned packages and a fresh run. The host sample keeps its project graph and uses packages for the product references.

- Run `& $skill -Mode Drive @inputs @run -Cases di`. [DI package smoke](../../../../scripts/di-package-smoke-test.ps1) compiles independent applications and the host. Their scoped calls return `RESULT 42 101 202`.
- The packaged [sample host](../../../../samples/Zendiator.Sample.Host/Program.cs) creates a household, rejects an empty name, and logs invalidation followed by audit for the same purge before publish completes. It also dispatches the void, ref-like, generic, and streaming cases.
- The [stream case](stream.md) runs the existing struct upstream consumer's eager dependency and carrier checks. Require per-scope release, warm reuse, and rejection of the missing dependency by `ValidateOnBuild`. The [package case](packages.md) drives assembly attributes in a native host.

## Gotchas

Keep the scope through dispatch, enumeration and disposal. A mediator can reuse a Transient receiver. Use an explicitly shared DI lifetime for services that must share identity, as described in [the lifetime contract](../../../../docs/release/known-limitations.md#dependency-capture-and-lifetime).
