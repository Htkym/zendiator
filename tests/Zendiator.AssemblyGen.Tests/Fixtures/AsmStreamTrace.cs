namespace Zendiator.AssemblyGen.Tests;

[Middleware]
public sealed class AsmStreamTrace(Trace trace)
{
    public void Before(AsmNumbers request) => trace.Events.Add("s-before");
    public void Finally(AsmNumbers request) => trace.Events.Add("s-after");
}
