# Typed dispatch and pipelines

A generated mediator takes the declared request type and runs the chosen handler and stages. Commands can complete without a response. Multi-dispatch returns results in the declared handler order.

## Sub-features

- `dispatch-send` covers sync and async command, query, response and completion paths.
- `dispatch-open` covers explicit open generic routes, their concrete closures and closed routes.
- `dispatch-pipeline` covers hooks, transforms, wrappers, retry and cached results.
- `dispatch-multi` covers `SendAll` and `SendAllAsync` with ordered handlers.

## How to get to it (user POV)

Define a request and handler and call the generated facade from the application scope. Select the dispatch family in [ZendiatorConfiguration](../../../../src/Zendiator/Configuration/ZendiatorConfiguration.cs). Extend the route via [Send hooks](../../../../src/Zendiator.Abstractions/Requests/SendHooks.cs), an [async continuation](../../../../src/Zendiator.Abstractions/Requests/IRequestContinuation.cs) or a [sync continuation](../../../../src/Zendiator.Abstractions/Synchronous/ISyncRequestContinuation.cs). The [guide](../../../../docs/getting-started.md#choose-how-to-dispatch) shows the matching calls.

## Driving it with PowerShell

Preconditions: a pinned feed and the checked-out samples.

- Run `& $skill -Mode Drive @inputs @run -Cases dispatch`. [GettingStarted](../../../../samples/Zendiator.Sample.GettingStarted/Program.cs) sends a sync request, applies an async transform and returns transformed stream items. Expect `42`, `Hello, Ada!` and `20, 40`.
- [GenericLookup](../../../../samples/Zendiator.Sample.GenericLookup/Program.cs) dispatches two closures and a closed command and query. Expect `Keyboard`, `Ada` and `3`.
- [ComposedApp](../../../../samples/Zendiator.Sample.ComposedApp/Program.cs) retries a real transient failure. Read attempts reach two and stay there on the cache hit. Expect ordered sync results of 15 and 16, async results of 25 and 26, and stream results of number=20 and number=40. The [DI case](di.md) also drives a void/ref-like sync route and legacy request.

## Gotchas

Await each `ValueTask` once and keep the call and its await in the same exception boundary. The source and logs are the authority for order and side effects. See the [completion and failure contract](../../../../docs/release/known-limitations.md#completion-cancellation-and-failures).
