using Zendiator;

namespace Zendiator.Allocation.Tests;

[UseMiddleware<PassThrough>]
public readonly record struct Ping(int Value) : IRequest<int>;
