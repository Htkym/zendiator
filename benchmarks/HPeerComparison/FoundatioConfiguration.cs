using F = Foundatio.Mediator;
[assembly: F.MediatorConfiguration(HandlerDiscovery = F.HandlerDiscovery.Explicit,
    HandlerLifetime = F.MediatorLifetime.Scoped, MiddlewareLifetime = F.MediatorLifetime.Scoped)]
