#if !BASELINE
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

namespace Probes21;

[InlineUnion<Left, Right>]
public readonly partial struct Attributed;

internal static class GeneratedUnionChecks
{
    internal static void Run(Measurements measurements)
    {
        var services = new ServiceCollection();
        services.AddZendiator<Cases>(c =>
        {
            c.AddHandler<Both>();
            c.GenerateRequestUnion("Command");
            c.RequestUnion<Attributed>();
        });
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<Generated.Cases.IZendiator>();
        measurements.Run("registered-union-create-send", 16_000_000, -1, n =>
        {
            long sum = 0;
            for (var i = 0; i < n; i++)
            {
                var value = i * 2 + 1;
                Generated.Cases.Command request = (i & 1) == 0 ? new Left(value) : new Right(value);
                sum += mediator.Send(in request);
            }
            return sum;
        });
        measurements.Run("attributed-union-create-send", 16_000_000, -1, n =>
        {
            long sum = 0;
            for (var i = 0; i < n; i++)
            {
                var value = i * 2 + 1;
                Attributed request = (i & 1) == 0 ? new Left(value) : new Right(value);
                sum += mediator.Send(in request);
            }
            return sum;
        });
    }
}

public sealed class Cases;
#endif
