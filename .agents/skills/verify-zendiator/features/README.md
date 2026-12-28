# Zendiator verification map

The package feed, SDK and scratch prerequisites are in [Verify Zendiator](../SKILL.md). For a single recipe, use the same `$skill`, `$inputs` and `$run` bindings and select its case. Use a fresh scratch and evidence directory for each invocation. A release drives the entire map on the same package set and commit.

| Case | Consumer surface |
| --- | --- |
| [`packages`](packages.md) | PackageReference, project boundaries, build assets and Native AOT |
| [`dispatch`](dispatch.md) | Typed sync and async Send, query and command contracts, open generics and multi-dispatch |
| [`di`](di.md) | Explicit and discovered registrations, notifications and scoped lifetime |
| [`stream`](stream.md) | Typed Stream, middleware, sink, callbacks, ownership and pooled producer |
| [`union`](union.md) | C# 15 named request Union and response Union consumption |
| [`adapters`](adapters.md) | Test mediator, subrequest spy, execution plan, outbox, HTTP, telemetry and Native AOT |
| [`pubsub`](pubsub.md) | Keyed streams, replay, scope cleanup, generated notification forwarding and cross-assembly spies |
| [`codefix`](codefix.md) | Generated diagnostics and the optional Roslyn code action |

Run [release checks](release.md) separately from `-Cases`. They cover per-runtime limits, peer rankings, generated unions and published packages.

Each recipe records the command and the observable result. Report package restore, build, user behavior, and any delimited path separately. A successful build alone does not establish dispatch, execution order, ownership or an applied edit.
