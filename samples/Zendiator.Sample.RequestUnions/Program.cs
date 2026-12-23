#:property TargetFramework=net11.0
#:property LangVersion=15.0
#:package Zendiator@2.0.0
#:package Microsoft.Extensions.DependencyInjection@10.0.0

using Generated.App;
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

var services = new ServiceCollection();
services.AddZendiator<App>(static configuration =>
{
    configuration.ScanHandlers<App>();
    configuration.RequestUnion<RegistrationRequest>();
    configuration.UseMiddleware<TrimImportedName>();
    configuration.UseMiddleware<RequireName>();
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

public interface IRegistration : IRequest<RegistrationOutcome>
{
    string Name
    {
        get;
    }
}

public sealed record RegisterHousehold(string Name) : IRegistration;
public readonly record struct ImportHousehold(string Name) : IRegistration;
public readonly record struct HouseholdId(Guid Value);
public readonly record struct ValidationError(string Field, string Message);

[Handler]
public sealed class RegisterHouseholdHandler : IRequestHandler<RegisterHousehold, RegistrationOutcome>
{
    public ValueTask<RegistrationOutcome> HandleAsync(RegisterHousehold request, CancellationToken token) =>
        new(new RegistrationOutcome(new HouseholdId(Guid.NewGuid())));
}

[Handler]
public sealed class ImportHouseholdHandler : IRequestHandler<ImportHousehold, RegistrationOutcome>
{
    public ValueTask<RegistrationOutcome> HandleAsync(ImportHousehold request, CancellationToken token) =>
        new(new RegistrationOutcome(new HouseholdId(Guid.NewGuid())));
}

[Middleware]
public sealed class TrimImportedName
{
    public ImportHousehold Before(ImportHousehold request) => request with { Name = request.Name?.Trim() ?? string.Empty };
}

[Middleware]
public sealed class RequireName
{
    public static ValidationError? Before<TRequest>(in TRequest request) where TRequest : IRegistration =>
        string.IsNullOrWhiteSpace(request.Name) ? new ValidationError("Name", "Name must not be empty.") : null;
}
