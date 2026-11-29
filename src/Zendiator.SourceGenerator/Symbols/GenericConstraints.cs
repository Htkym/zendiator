using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static Zendiator.SourceGenerator.SymbolUtilities;

namespace Zendiator.SourceGenerator;

internal static class GenericConstraints
{
    internal static bool SatisfiesConstraints(INamedTypeSymbol type, ITypeSymbol[] args, Compilation compilation)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (!SatisfiesParameterConstraints(type, args, i, compilation))
                return false;
        }
        return true;
    }

    internal static bool SatisfiesParameterConstraints(INamedTypeSymbol type, ITypeSymbol[] args, int i, Compilation compilation)
    {
        var parameter = type.TypeParameters[i];
        var arg = args[i];
        var nullableValue = arg is INamedTypeSymbol n && n.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
        if ((parameter.HasReferenceTypeConstraint && !arg.IsReferenceType) ||
            (parameter.HasValueTypeConstraint && (!arg.IsValueType || nullableValue)) ||
            (parameter.HasUnmanagedTypeConstraint && !arg.IsUnmanagedType) ||
            (parameter.HasNotNullConstraint && (arg.NullableAnnotation == NullableAnnotation.Annotated || nullableValue)) ||
            (parameter.HasReferenceTypeConstraint && parameter.ReferenceTypeConstraintNullableAnnotation != NullableAnnotation.Annotated && arg.NullableAnnotation == NullableAnnotation.Annotated))
            return false;
        if (parameter.HasConstructorConstraint && !arg.IsValueType &&
            arg is not ITypeParameterSymbol { HasConstructorConstraint: true } &&
            (arg is not INamedTypeSymbol named || named.IsAbstract ||
             !named.InstanceConstructors.Any(c => c.DeclaredAccessibility == Accessibility.Public && c.Parameters.Length == 0)))
            return false;
        foreach (var constraint in parameter.ConstraintTypes)
        {
            var resolved = Substitute(constraint, type, args, compilation);
            if (arg is INamedTypeSymbol refArg && refArg.IsRefLikeType)
            {
                // No boxing conversion exists for ref structs; verify the
                // interface implementation directly instead.
                if (resolved is INamedTypeSymbol required &&
                    refArg.AllInterfaces.Any(i => Same(i, required)))
                    continue;
                return false;
            }
            var conversion = ((CSharpCompilation)compilation).ClassifyConversion(arg, resolved);
            if (!(conversion.IsIdentity || conversion.IsImplicit && (conversion.IsReference || conversion.IsBoxing)))
                return false;
        }
        return true;
    }

    internal static ITypeSymbol Substitute(ITypeSymbol symbol, INamedTypeSymbol owner, ITypeSymbol[] args, Compilation compilation)
    {
        if (symbol is ITypeParameterSymbol p && Same(p.ContainingSymbol, owner))
            return p.NullableAnnotation == NullableAnnotation.Annotated
                ? args[p.Ordinal].WithNullableAnnotation(NullableAnnotation.Annotated) : args[p.Ordinal];
        if (symbol is IArrayTypeSymbol array)
        {
            var element = Substitute(array.ElementType, owner, args, compilation);
            return compilation.CreateArrayTypeSymbol(element, array.Rank, element.NullableAnnotation)
                .WithNullableAnnotation(array.NullableAnnotation);
        }
        if (symbol is INamedTypeSymbol named && named.IsGenericType)
        {
            var definition = named.ContainingType == null ? named.OriginalDefinition :
                ((INamedTypeSymbol)Substitute(named.ContainingType, owner, args, compilation)).GetTypeMembers(named.Name, named.Arity)
                    .Single(member => Same(member.OriginalDefinition, named.OriginalDefinition));
            if (named.Arity != 0)
            {
                var arguments = named.TypeArguments.Select(t => Substitute(t, owner, args, compilation)).ToImmutableArray();
                definition = definition.Construct(arguments, arguments.Select(t => t.NullableAnnotation).ToImmutableArray());
            }
            return definition.WithNullableAnnotation(named.NullableAnnotation);
        }
        return symbol;
    }

    internal static MergedParam FromTypeParam(ITypeParameterSymbol p)
    {
        var m = new MergedParam(CanonicalSymbolName.Identifier(p.Name))
        {
            Class = p.HasReferenceTypeConstraint,
            ClassNullable = p.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.Annotated,
            Struct = p.HasValueTypeConstraint,
            Unmanaged = p.HasUnmanagedTypeConstraint,
            NotNull = p.HasNotNullConstraint,
            New = p.HasConstructorConstraint,
            HasPrimary = p.HasReferenceTypeConstraint || p.HasValueTypeConstraint || p.HasUnmanagedTypeConstraint,
            AllowsRefLike = p.AllowsRefLikeType,
        };
        m.Types.AddRange(p.ConstraintTypes);
        return m;
    }

    internal static string PrimaryOf(MergedParam m) => m.Class ? "class" : m.Unmanaged ? "unmanaged" : m.Struct ? "struct" : "";

    internal static bool MergeHandlerParam(MergedParam target, ITypeParameterSymbol source, INamedTypeSymbol handlerDef, ITypeSymbol[] mapArgs,
        Compilation compilation, bool preserveObliviousConstraints = false)
    {
        var sourcePrimary = source.HasReferenceTypeConstraint ? "class" : source.HasUnmanagedTypeConstraint ? "unmanaged" : source.HasValueTypeConstraint ? "struct" : "";
        var targetPrimary = PrimaryOf(target);
        if (sourcePrimary.Length != 0 && targetPrimary.Length != 0)
        {
            var compatible = sourcePrimary == targetPrimary ||
                (sourcePrimary == "unmanaged" && targetPrimary == "struct") ||
                (sourcePrimary == "struct" && targetPrimary == "unmanaged");
            if (!compatible)
                return false;
            if (targetPrimary == "struct" && sourcePrimary == "unmanaged")
                target.Unmanaged = true;
        }
        else if (sourcePrimary.Length != 0)
        {
            target.Class = source.HasReferenceTypeConstraint;
            target.Struct = source.HasValueTypeConstraint;
            target.Unmanaged = source.HasUnmanagedTypeConstraint;
            target.HasPrimary = true;
        }
        if (source.HasReferenceTypeConstraint)
            target.ClassNullable = target.ClassNullable &&
                (source.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.Annotated ||
                    preserveObliviousConstraints && source.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.None);
        target.NotNull = target.NotNull || source.HasNotNullConstraint;
        target.New = target.New || source.HasConstructorConstraint;
        foreach (var constraint in source.ConstraintTypes)
        {
            var mapped = Substitute(constraint, handlerDef, mapArgs, compilation);
            var existing = target.Types.FindIndex(t => Same(t, mapped));
            if (existing < 0)
                target.Types.Add(mapped);
            else if (mapped.NullableAnnotation == NullableAnnotation.NotAnnotated)
                target.Types[existing] = target.Types[existing].WithNullableAnnotation(NullableAnnotation.NotAnnotated);
        }
        return true;
    }

    internal static string RenderConstraints(MergedParam m, Compilation compilation)
    {
        var parts = new List<string>();
        if (m.Class)
            parts.Add(m.ClassNullable ? "class?" : "class");
        else if (m.Unmanaged)
            parts.Add("unmanaged");
        else if (m.Struct)
            parts.Add("struct");
        if (m.NotNull && !m.Class && !m.Struct && !m.Unmanaged)
            parts.Add("notnull");
        foreach (var t in m.Types)
            parts.Add(CanonicalSymbolName.Display(t, compilation));
        if (m.New && !m.Struct && !m.Unmanaged)
            parts.Add("new()");
        if (m.AllowsRefLike)
            parts.Add("allows ref struct");
        if (parts.Count == 0)
            return "";
        return $" where {m.Name} : {string.Join(", ", parts)}";
    }
}
