using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using static Zendiator.SourceGenerator.SymbolUtilities;
using static Zendiator.SourceGenerator.MarkedHandlerDiscovery;

namespace Zendiator.SourceGenerator;

/// <summary>Binds explicit factory ownership and completion; bodies never grant an ownership transfer.</summary>
internal static class SessionFactoryContractBinding
{
    private static readonly (string Name, FusionOwnership Ownership, BoundCompletionKind Completion)[] Roles =
    {
        ("IOwnedSessionFactory`2", FusionOwnership.OwnedSession, BoundCompletionKind.Synchronous),
        ("IBorrowedSessionFactory`2", FusionOwnership.BorrowedResource, BoundCompletionKind.Synchronous),
        ("IAsyncOwnedSessionFactory`2", FusionOwnership.OwnedSession, BoundCompletionKind.ValueTask),
        ("IAsyncBorrowedSessionFactory`2", FusionOwnership.BorrowedResource, BoundCompletionKind.ValueTask)
    };

    internal static (BoundSessionModel? Session, bool CompilerOwnsError) Bind(INamedTypeSymbol factory,
        INamedTypeSymbol session, INamedTypeSymbol request, BoundDispatchFamily family, string anchor,
        Compilation compilation, List<CompositionDiagnosticFact> facts, CanonicalStreamOpenBinding? open = null,
        bool validateAsyncNullability = false)
    {
        string Name(ITypeSymbol symbol) => open?.Display(symbol) ?? CanonicalSymbolName.Display(symbol, compilation, preserveOblivious: validateAsyncNullability);
        string ServiceName(INamedTypeSymbol symbol) => open?.DisplayService(symbol) ?? CanonicalSymbolName.DisplayService(symbol, compilation);
        void Reject(string key, string message) => facts.Add(new(key, anchor, message));
        if (factory.TypeKind == TypeKind.Error)
            return (null, true);
        if (factory.IsRefLikeType)
        {
            Reject("RefLikeCapture", "A session factory cannot be captured as a DI service.");
            return (null, false);
        }
        if (factory.IsAbstract || factory.IsStatic || factory.IsUnboundGenericType || HasOpenShape(factory) && (open == null || !open.Contains(factory)) ||
            factory.TypeKind is not (TypeKind.Class or TypeKind.Struct))
        {
            Reject("UnsupportedGenerationShape", "A session factory requires a closed, concrete class or struct.");
            return (null, false);
        }
        if (!compilation.IsSymbolAccessibleWithin(factory, compilation.Assembly))
        {
            Reject("InaccessibleStage", "The session factory is inaccessible to generated code.");
            return (null, false);
        }
        var assembly = compilation.GetTypeByMetadataName(ContractNames.Handler)?.ContainingAssembly;
        var matches = Roles.SelectMany(role => factory.AllInterfaces
            .Where(i => Same(i.OriginalDefinition, assembly?.GetTypeByMetadataName("Zendiator." + role.Name)))
            .Select(i => (Contract: i, role.Ownership, role.Completion))).ToArray();
        var relevant = matches.Where(m => Matches(request, m.Contract.TypeArguments[0]) &&
            Matches(session, m.Contract.TypeArguments[1])).ToArray();
        bool Matches(ITypeSymbol supplied, ITypeSymbol parameter) => validateAsyncNullability
            ? MatchesGuardedRequest(compilation, supplied, parameter)
            : RegistrationIdentity(supplied, compilation) == RegistrationIdentity(parameter, compilation);
        if (relevant.Length == 0)
        {
            Reject(matches.Length == 0 ? "StageContractMismatch" : "StageTypeMismatch",
                $"Factory {Name(factory)} requires one explicit session factory contract for {Name(request)} and {Name(session)}.");
            return (null, false);
        }
        if (relevant.Length != 1)
        {
            Reject("AmbiguousStageContract", "Declare one factory ownership/completion contract for this request and session; no contract is preferred implicitly.");
            return (null, false);
        }
        var selected = relevant[0];
        var sync = family is BoundDispatchFamily.SendSync or BoundDispatchFamily.SendAllSync;
        if (sync && selected.Completion == BoundCompletionKind.ValueTask)
        {
            Reject("AsyncHookOnSyncRoute", "An asynchronous session factory cannot run on a synchronous route; blocking conversion is unsupported.");
            return (null, false);
        }
        var acquire = Callback(factory, selected.Contract, BoundCallbackPhase.SessionAcquire, selected.Completion);
        if (acquire == null)
            return (null, true);
        BoundCallbackModel? cleanup = null;
        string? cleanupContractName = null;
        if (selected.Ownership == FusionOwnership.OwnedSession)
        {
            // Compilation-wide lookup prefers source homonyms. Anchor cleanup to the compiler's Cor Library.
            var framework = compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly;
            var disposable = sync ? compilation.GetSpecialType(SpecialType.System_IDisposable) :
                framework?.GetTypeByMetadataName("System.IAsyncDisposable");
            var returnType = sync ? compilation.GetSpecialType(SpecialType.System_Void) :
                framework?.GetTypeByMetadataName("System.Threading.Tasks.ValueTask");
            var members = disposable?.GetMembers().OfType<IMethodSymbol>().ToArray();
            var member = members?.Length == 1 ? members[0] : null;
            if (disposable == null || disposable.TypeKind != TypeKind.Interface || disposable.Arity != 0 ||
                member == null || member.Name != (sync ? "Dispose" : "DisposeAsync") || member.IsStatic ||
                member.MethodKind != MethodKind.Ordinary || member.Arity != 0 || !member.Parameters.IsEmpty ||
                member.ReturnsByRef || member.ReturnsByRefReadonly || returnType == null || returnType.TypeKind == TypeKind.Error ||
                !Same(member.ReturnType, returnType))
            {
                Reject("StageContractMismatch", "Owned cleanup requires the framework's parameterless Dispose/DisposeAsync contract and its exact void/ValueTask return type.");
                return (null, false);
            }
            var contract = session.AllInterfaces.FirstOrDefault(i => Same(i, disposable));
            if (contract == null)
            {
                Reject("StageContractMismatch", "An Owned session requires " + (sync ? "IDisposable" : "IAsyncDisposable") + " on this route.");
                return (null, false);
            }
            cleanup = Callback(session, contract, BoundCallbackPhase.SessionCleanup,
                sync ? BoundCompletionKind.Synchronous : BoundCompletionKind.ValueTask);
            if (cleanup == null)
                return (null, true);
            cleanupContractName = Name(contract);
        }
        return (new(Identity(factory), Identity(session), acquire, selected.Ownership, cleanup)
        {
            SuppliesCallbackReceiver = true,
            FactoryIsGeneric = factory.IsGenericType,
            FactoryIsPublic = Public(factory),
            FactoryHierarchy = StageContractBinding.DescribeHierarchy(factory),
            SyncEmission = family is (BoundDispatchFamily.SendSync or BoundDispatchFamily.SendAllSync) && factory.TypeKind is (TypeKind.Class or TypeKind.Struct) && compilation.IsSymbolAccessibleWithin(factory, compilation.Assembly)
                    ? new(ServiceName(factory), ServiceName(selected.Contract), selected.Contract.GetMembers().OfType<IMethodSymbol>().Single().Name, cleanupContractName)
                    {
                        FactoryIsValueType = factory.IsValueType,
                        IsSourceDeclaration = factory.Locations.Any(l => l.IsInSource)
                    } : null,
            AsyncEmission = family is (BoundDispatchFamily.SendAsync or BoundDispatchFamily.SendAllAsync or BoundDispatchFamily.Stream) && factory.TypeKind is (TypeKind.Class or TypeKind.Struct) && compilation.IsSymbolAccessibleWithin(factory, compilation.Assembly)
                    ? new(ServiceName(factory), validateAsyncNullability ? Name(selected.Contract) : ServiceName(selected.Contract),
                        selected.Contract.GetMembers().OfType<IMethodSymbol>().Single().Name,
                        cleanupContractName, selected.Completion == BoundCompletionKind.ValueTask)
                    {
                        FactoryIsValueType = factory.IsValueType,
                        IsSourceDeclaration = factory.Locations.Any(l => l.IsInSource)
                    } : null
        }, false);
    }

    private static BoundCallbackModel? Callback(INamedTypeSymbol type, INamedTypeSymbol contract,
        BoundCallbackPhase phase, BoundCompletionKind completion)
    {
        var members = contract.GetMembers().OfType<IMethodSymbol>().ToArray();
        var member = members.Length == 1 ? members[0] : null;
        if (member == null)
            return null;
        var implementation = type.FindImplementationForInterfaceMember(member) as IMethodSymbol;
        if (implementation == null || implementation.IsStatic ||
            implementation.MethodKind is not (MethodKind.Ordinary or MethodKind.ExplicitInterfaceImplementation) ||
            implementation.Arity != member.Arity || implementation.Parameters.Length != member.Parameters.Length ||
            implementation.ReturnsByRef != member.ReturnsByRef || implementation.ReturnsByRefReadonly != member.ReturnsByRefReadonly ||
            !Same(implementation.ReturnType, member.ReturnType) || implementation.Parameters.Zip(member.Parameters,
                (actual, expected) => actual.RefKind == expected.RefKind && Same(actual.Type, expected.Type)).Any(matches => !matches))
            return null;
        return new(phase, completion, Identity(contract),
            implementation.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat) + "/" + implementation.DeclaredAccessibility +
            "/explicit=" + !implementation.ExplicitInterfaceImplementations.IsEmpty + "/virtual=" + implementation.IsVirtual +
            "/override=" + implementation.IsOverride + "/abstract=" + implementation.IsAbstract,
            new(implementation.Parameters.Select(p => new BoundParameterModel(Identity(p.Type), p.RefKind.ToString(), p.ScopedKind.ToString()))),
            Identity(implementation.ReturnType), Constraints(implementation.TypeParameters), completion == BoundCompletionKind.ValueTask);
    }
}
