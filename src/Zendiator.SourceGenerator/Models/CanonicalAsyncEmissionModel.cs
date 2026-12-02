using System.Linq;
using Microsoft.CodeAnalysis;

namespace Zendiator.SourceGenerator;

internal sealed record AsyncFrameworkTypes(string Token, string Task, string TaskOf)
{
    internal static AsyncFrameworkTypes Default
    {
        get;
    } = new(
        "global::System.Threading.CancellationToken", "global::System.Threading.Tasks.ValueTask", "global::System.Threading.Tasks.ValueTask");

    internal string Result(string? response) => response == null ? Task : TaskOf + "<" + response + ">";

    internal static IMethodSymbol? HandleAsync(INamedTypeSymbol? type) =>
        type?.GetMembers("HandleAsync").OfType<IMethodSymbol>().SingleOrDefault();

    internal static AsyncFrameworkTypes Bind(IAssemblySymbol assembly, Compilation compilation)
    {
        var response = HandleAsync(assembly.GetTypeByMetadataName(ContractNames.Handler));
        var empty = HandleAsync(assembly.GetTypeByMetadataName(ContractNames.VoidHandler));
        if (response is not { Parameters.Length: 2, ReturnType: INamedTypeSymbol task } || empty == null)
            return Default;
        var definition = CanonicalSymbolName.Display(task.ConstructUnboundGenericType(), compilation);
        return new(CanonicalSymbolName.Display(response.Parameters[1].Type, compilation),
            CanonicalSymbolName.Display(empty.ReturnType, compilation), definition.Substring(0, definition.Length - 2));
    }
}

internal sealed record BoundAsyncHandlerEmission(string RequestName, string HandlerName, string ContractName, string MethodName, string? ResultName)
{
    public string PublicRequestName { get; init; } = RequestName;
    public AsyncFrameworkTypes Framework { get; init; } = AsyncFrameworkTypes.Default;
    public bool RequestIsValueType
    {
        get; init;
    }
    public bool HandlerIsValueType
    {
        get; init;
    }
    public BoundAsyncCallTargetEmission? CallTarget
    {
        get; init;
    }
}
internal sealed record BoundAsyncFactoryEmission(string FactoryName, string ContractName, string MethodName, string? CleanupContractName, bool AwaitAcquire)
{
    public bool FactoryIsValueType
    {
        get; init;
    }
    public bool IsSourceDeclaration
    {
        get; init;
    }
}
internal sealed record CanonicalAsyncCompositionEmission(int Index, string Namespace, string? MarkerName, bool UseLocalHandlers,
    BoundAsyncHandlerEmission Handler, BoundAsyncFactoryEmission? Factory, bool HasEmptyPipeline, BoundDispatchFamily? PipelineFamily, string MicrosoftDiProviderName)
{
    public BoundStreamGenericEmission? Generic
    {
        get; init;
    }
    public BoundStreamOpenRegistration? OpenRegistration
    {
        get; init;
    }
    public EquatableArray<string> ExternAliases
    {
        get; init;
    }
    public EquatableArray<string> ExplicitHandlerTypes
    {
        get; init;
    }
    public EquatableArray<string> CatalogMarkerTypes
    {
        get; init;
    }
    public EquatableArray<string> RequestUnionTypes
    {
        get; init;
    }
    public EquatableArray<BoundAsyncHookEmission> Hooks { get; init; } = new(System.Array.Empty<BoundAsyncHookEmission>());
}
internal sealed record BoundAsyncCallTargetEmission(string ReceiverName, string ImplementationTypeName, string MethodName,
    EquatableArray<string> ParameterTypes, bool RequiresExactReceiver);
internal sealed record BoundAsyncHookCallbackEmission(string ContractName, string MethodName)
{
    public string? RequestName
    {
        get; init;
    }
    public BoundAsyncCallTargetEmission? CallTarget
    {
        get; init;
    }
}
internal sealed record BoundAsyncHookEmission(string HookName, BoundAsyncHookCallbackEmission Before,
    BoundAsyncHookCallbackEmission Success, BoundAsyncHookCallbackEmission Exception, BoundAsyncHookCallbackEmission Finally)
{
    public bool HookIsValueType
    {
        get; init;
    }
    public BoundAsyncFactoryEmission? Factory
    {
        get; init;
    }
}
internal sealed record CanonicalAsyncEmissionModel(EquatableArray<CanonicalAsyncCompositionEmission> Compositions);
