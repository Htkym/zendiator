using Zendiator;

namespace Zendiator.Allocation.Tests;

public readonly record struct Direct(int Value) : IRequest<int>;
