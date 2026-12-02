#:property TargetFramework=net11.0
#:property LangVersion=15.0
#:package Zendiator@1.1.0
#:package Microsoft.Extensions.DependencyInjection@10.0.0

using Microsoft.Extensions.DependencyInjection;
using Zendiator;
using Zendiator.DependencyInjection;
using Zendiator.Generated.App;

var services = new ServiceCollection();
services.AddZendiator<App>(static configuration =>
{
    configuration.RequestUnion<RegistrationRequest>();
    configuration.Handlers<RegisterHousehold>(DispatchFamily.SendAsync, typeof(RegisterHouseholdHandler));
    configuration.Handlers<ImportHousehold>(DispatchFamily.SendAsync, typeof(ImportHouseholdHandler));
    configuration.Pipeline<ImportHousehold>(DispatchFamily.SendAsync, Stage.Hook<TrimImportedName>());
});

await using var provider = services.BuildServiceProvider();
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();

RegistrationRequest request = new RegisterHousehold("Ada");
Print(await mediator.SendAsync(request));
request = new RegisterHousehold("   ");
Print(await mediator.SendAsync(request));
request = new ImportHousehold(" ");
Print(await mediator.SendAsync(request));

static void Print(RegistrationOutcome outcome) => Console.WriteLine(outcome switch
{
    HouseholdId id => $"Registered household {id.Value}",
    ValidationError error => $"{error.Field}: {error.Message}",
    _ => throw new InvalidOperationException("The registration produced no outcome.")
});

[ZendiatorComposition("requestUnions")]
public sealed class App;

public union RegistrationRequest(RegisterHousehold, ImportHousehold);
public union RegistrationOutcome(HouseholdId, ValidationError);

public sealed record RegisterHousehold(string Name) : IRequest<RegistrationOutcome>;
public readonly record struct ImportHousehold(string Name) : IRequest<RegistrationOutcome>;
public readonly record struct HouseholdId(Guid Value);
public sealed record ValidationError(string Field, string Message);

[Handler]
public sealed class RegisterHouseholdHandler : IRequestHandler<RegisterHousehold, RegistrationOutcome>
{
    public ValueTask<RegistrationOutcome> HandleAsync(RegisterHousehold request, CancellationToken token) =>
        ValueTask.FromResult(Registration.Register(request.Name));
}

[Handler]
public sealed class ImportHouseholdHandler : IRequestHandler<ImportHousehold, RegistrationOutcome>
{
    public ValueTask<RegistrationOutcome> HandleAsync(ImportHousehold request, CancellationToken token) =>
        ValueTask.FromResult(Registration.Register(request.Name));
}

public sealed class TrimImportedName : ISendRequestTransform<ImportHousehold>
{
    public ImportHousehold Before(ImportHousehold request, CancellationToken token) =>
        request with { Name = request.Name.Trim() };
}

file static class Registration
{
    public static RegistrationOutcome Register(string name) => string.IsNullOrWhiteSpace(name)
        ? new ValidationError("Name", "Name must not be empty.")
        : new HouseholdId(Guid.NewGuid());
}
