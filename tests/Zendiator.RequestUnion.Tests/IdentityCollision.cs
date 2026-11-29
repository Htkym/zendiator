#if ALIASED_CASE || REJECT_WRONG_CASE
extern alias producer;
#endif
#if ALIASED_ARGUMENT_EXCEPTION
extern alias framework;
using FrameworkArgumentException = framework::System.ArgumentException;
#endif
#if ALIASED_CASE || REJECT_WRONG_CASE
using Choice = producer::Shared.Choice;
using B = producer::Shared.B;
#else
using Choice = Shared.Choice;
using B = Shared.B;
#endif
#if ALIASED_CASE
using A = producer::Shared.A;
#else
using A = Shared.A;
#endif
using Microsoft.Extensions.DependencyInjection;
using Zendiator;
using Zendiator.DependencyInjection;

var services = new ServiceCollection();
services.AddZendiator<IdentityApp>(static configuration =>
{
    configuration.Handlers<A>(DispatchFamily.SendAsync, typeof(CollisionHandler));
    configuration.Handlers<B>(DispatchFamily.SendAsync, typeof(CollisionHandler));
    configuration.RequestUnion<Choice>();
});

#if ALIASED_CASE || ALIASED_ARGUMENT_EXCEPTION || SHADOWED_ARGUMENT_EXCEPTION
await using var provider = services.BuildServiceProvider();
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<global::Zendiator.Generated.IdentityApp.IZendiator>();
Choice choice = new A();
if (await mediator.SendAsync(choice) != 1)
    throw new InvalidOperationException("The first case did not use the producer handler route.");
choice = new B();
if (await mediator.SendAsync(choice) != 2)
    throw new InvalidOperationException("The second case did not use the producer handler route.");
#if ALIASED_ARGUMENT_EXCEPTION || SHADOWED_ARGUMENT_EXCEPTION
try
{
    _ = mediator.SendAsync(default(Choice));
    throw new InvalidOperationException("An empty union was dispatched.");
}
#if ALIASED_ARGUMENT_EXCEPTION
catch (FrameworkArgumentException error) when (error.GetType() == typeof(FrameworkArgumentException) && error.ParamName == "request") { }
#else
catch (Exception error) when (error.GetType().FullName == "System.ArgumentException" && error.GetType().Assembly == typeof(Exception).Assembly &&
    error.GetType().GetProperty("ParamName")?.GetValue(error) is "request") { }
#endif
#endif
Console.WriteLine("ALIASED UNION ALL-OK");
#endif

[ZendiatorComposition("identity")]
public sealed class IdentityApp;

[Handler]
public sealed class CollisionHandler : IRequestHandler<A, int>, IRequestHandler<B, int>
{
    public ValueTask<int> HandleAsync(A request, CancellationToken token) => new(1);
    public ValueTask<int> HandleAsync(B request, CancellationToken token) => new(2);
}

#if ALIASED_CASE || REJECT_WRONG_CASE || REJECT_SHADOWED_CASE
namespace Shared
{
    public sealed class A : IRequest<int>;
}
#endif

#if ALIASED_ARGUMENT_EXCEPTION || SHADOWED_ARGUMENT_EXCEPTION
namespace System
{
    public sealed class ArgumentException(string message, string parameterName) : Exception(message)
    {
        public string ParamName { get; } = parameterName;
    }
}
#endif
