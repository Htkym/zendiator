using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Zendiator.SourceGenerator;

internal sealed class StreamIterator(SemanticModel model, CancellationToken cancellationToken) : CSharpSyntaxRewriter
{
    private const string TaskType = "global::System.Threading.Tasks.ValueTask";
    private const string Builders = "global::System.Runtime.CompilerServices.";
    private static readonly SymbolDisplayFormat NameFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .WithMiscellaneousOptions(SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions |
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private readonly Dictionary<ISymbol, string> _locals = new(SymbolEqualityComparer.Default);
    private readonly StringBuilder _fields = new();
    private readonly StringBuilder _reset = new();
    private bool _unsupported, _yields;

    internal static string? TryConvert(IMethodSymbol method, Compilation compilation, CancellationToken cancellationToken = default)
    {
        if (!method.IsAsync || method.IsVirtual || method.IsAbstract || method.IsOverride ||
            !method.IsStatic && !method.ContainingType.IsSealed ||
            method.IsGenericMethod || method.ContainingType.IsGenericType ||
            method.MethodKind != MethodKind.Ordinary ||
            method.Parameters.Length is not (1 or 2) ||
            method.Parameters.Length == 2 && method.Parameters[1].Type.ToDisplayString() != "System.Threading.CancellationToken" ||
            method.ReturnType is not INamedTypeSymbol { TypeArguments.Length: 1 } result ||
            !SymbolEqualityComparer.Default.Equals(result.OriginalDefinition, compilation.GetTypeByMetadataName("System.Collections.Generic.IAsyncEnumerable`1")) ||
            method.DeclaringSyntaxReferences.Length != 1 ||
            method.DeclaringSyntaxReferences[0].GetSyntax(cancellationToken) is not MethodDeclarationSyntax { Body: { } body } ||
            body.ContainsDirectives || body.ContainsDiagnostics || !compilation.ContainsSyntaxTree(body.SyntaxTree))
            return null;

        var model = compilation.GetSemanticModel(body.SyntaxTree);
        if (model.GetDiagnostics(body.Span, cancellationToken).Any(d => d.Severity == DiagnosticSeverity.Error))
            return null;
        var converter = new StreamIterator(model, cancellationToken);
        foreach (var parameter in method.Parameters)
            converter.AddField(parameter, parameter.Type);
        foreach (var node in body.DescendantNodes())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node is AwaitExpressionSyntax awaitExpression &&
                model.GetSymbolInfo(awaitExpression.Expression, cancellationToken).Symbol is IMethodSymbol { Name: "Yield", IsStatic: true } yield &&
                yield.ContainingType.ToDisplayString() == "System.Threading.Tasks.Task")
                converter._yields = true;
            if (node is VariableDeclaratorSyntax variable)
            {
                if (variable.Initializer == null || model.GetDeclaredSymbol(variable, cancellationToken) is not ILocalSymbol local ||
                    local.IsConst || local.RefKind != RefKind.None)
                    return null;
                converter.AddField(local, local.Type);
            }
            else if (node is ForStatementSyntax { Condition: { } condition } &&
                model.GetTypeInfo(condition, cancellationToken).Type?.SpecialType != SpecialType.System_Boolean)
                return null;
            else if (node is LocalDeclarationStatementSyntax declaration &&
                (!declaration.UsingKeyword.IsKind(SyntaxKind.None) || declaration.Declaration.Variables.Count != 1))
                return null;
            else if (node is not (BlockSyntax or TryStatementSyntax or FinallyClauseSyntax or
                YieldStatementSyntax or ForStatementSyntax or IfStatementSyntax or ElseClauseSyntax or
                LocalDeclarationStatementSyntax or VariableDeclarationSyntax or EqualsValueClauseSyntax or
                ExpressionStatementSyntax or ThrowStatementSyntax or AssignmentExpressionSyntax or
                PostfixUnaryExpressionSyntax or PrefixUnaryExpressionSyntax or BinaryExpressionSyntax or
                AwaitExpressionSyntax or InvocationExpressionSyntax or MemberAccessExpressionSyntax or
                IdentifierNameSyntax or PredefinedTypeSyntax or LiteralExpressionSyntax or CastExpressionSyntax or
                ParenthesizedExpressionSyntax or ArgumentListSyntax or ArgumentSyntax or ObjectCreationExpressionSyntax or
                IsPatternExpressionSyntax or UnaryPatternSyntax or ConstantPatternSyntax or
                ConditionalExpressionSyntax or ConditionalAccessExpressionSyntax or MemberBindingExpressionSyntax))
                return null;
        }

        var rewritten = (BlockSyntax)converter.Visit(body)!;
        return converter._unsupported ? null : converter.Emit(rewritten, result.TypeArguments[0]);
    }

    private void AddField(ISymbol symbol, ITypeSymbol type)
    {
        if (type.IsRefLikeType || type.IsAnonymousType || type.TypeKind is TypeKind.Dynamic or TypeKind.Error ||
            !model.Compilation.IsSymbolAccessibleWithin(type, model.Compilation.Assembly))
            _unsupported = true;
        var name = "__local" + _locals.Count;
        _locals.Add(symbol, name);
        _fields.AppendLine($"private {type.ToDisplayString(NameFormat)} {name} = default!;");
        _reset.AppendLine($"{name} = default!;");
    }

    public override SyntaxTrivia VisitTrivia(SyntaxTrivia trivia) =>
        trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia)
            ? SyntaxFactory.Space : trivia;

    public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node)
    {
        if (node.IsVar && node.Parent is VariableDeclarationSyntax declaration && declaration.Type == node)
            return node;
        var symbol = model.GetSymbolInfo(node, cancellationToken).Symbol;
        if (symbol != null && _locals.TryGetValue(symbol, out var name))
            return SyntaxFactory.IdentifierName(name).WithTriviaFrom(node);
        if (symbol is not (IPropertySymbol or IFieldSymbol or IMethodSymbol or INamedTypeSymbol) ||
            !model.Compilation.IsSymbolAccessibleWithin(symbol, model.Compilation.Assembly) ||
            symbol is IPropertySymbol { GetMethod: { } getter } &&
                !model.Compilation.IsSymbolAccessibleWithin(getter, model.Compilation.Assembly) ||
            symbol is IMethodSymbol method && (method.ReducedFrom != null || method.Parameters.Any(p => p.IsOptional)))
        {
            _unsupported = true;
            return node;
        }
        if (node.Parent is MemberAccessExpressionSyntax member && member.Name == node || node.Parent is MemberBindingExpressionSyntax)
            return node;
        if (symbol is INamedTypeSymbol type)
            return SyntaxFactory.ParseTypeName(type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).WithTriviaFrom(node);

        _unsupported = true;
        return node;
    }

    public override SyntaxNode VisitVariableDeclarator(VariableDeclaratorSyntax node)
    {
        var symbol = model.GetDeclaredSymbol(node, cancellationToken)!;
        return ((VariableDeclaratorSyntax)base.VisitVariableDeclarator(node)!)
            .WithIdentifier(SyntaxFactory.Identifier(_locals[symbol]));
    }

    public override SyntaxNode VisitLocalDeclarationStatement(LocalDeclarationStatementSyntax node)
    {
        var declaration = (VariableDeclaratorSyntax)VisitVariableDeclarator(node.Declaration.Variables[0]);
        return SyntaxFactory.ExpressionStatement(SyntaxFactory.AssignmentExpression(SyntaxKind.SimpleAssignmentExpression,
            SyntaxFactory.IdentifierName(declaration.Identifier), declaration.Initializer!.Value));
    }

    private string? Emit(BlockSyntax body, ITypeSymbol item)
    {
        var statements = body.Statements;
        if (statements.Count == 0)
            return null;
        var guarded = statements.Last() as TryStatementSyntax;
        var work = guarded?.Block.Statements ?? statements;
        if (work.Count == 0 || work.SelectMany(s => s.DescendantNodesAndSelf()).OfType<TryStatementSyntax>().Any())
            return null;
        var loop = work.Last() as ForStatementSyntax;
        if (body.DescendantNodes().OfType<ForStatementSyntax>().Any(other => other != loop) ||
            loop == null && work.Last() is not YieldStatementSyntax)
            return null;
        var setup = new StringBuilder("__local0 = Request;\n");
        if (_locals.Keys.OfType<IParameterSymbol>().Count() > 1)
            setup.AppendLine("__local1 = Token;");
        if (guarded != null)
        {
            if (guarded.Finally == null || statements.Take(statements.Count - 1)
                .Any(s => s.DescendantNodesAndSelf().OfType<YieldStatementSyntax>().Any()))
                return null;
            foreach (var statement in statements.Take(statements.Count - 1))
                setup.AppendLine(statement.ToString());
            setup.AppendLine("__entered = true;");
        }
        var code = new StringBuilder();
        var output = item.ToDisplayString(NameFormat);
        code.Append(_fields)
            .AppendLine($"private {output} __value = default!;")
            .AppendLine($"private {output} IteratorCurrent => __value;")
            .AppendLine("private int __position;");
        var yield = _yields && loop?.Statement is BlockSyntax loopBody &&
            body.DescendantNodes().OfType<AwaitExpressionSyntax>().Count() == 1 ?
            loopBody.Statements.SingleOrDefault(IsYield) : null;
        var async = yield == null && (work.Any(HasAwait) || guarded != null && statements.Take(statements.Count - 1).Any(HasAwait));
        var end = async ? "return false;" : "return new(false);";
        var emit = async ? "return true;" : "return new(true);";
        if (async)
            code.AppendLine($"[{Builders}AsyncMethodBuilder(typeof({Builders}PoolingAsyncValueTaskMethodBuilder<>))]");
        code.AppendLine($"private {(async ? "async " : "")}{TaskType}<bool> IteratorNextAsync()")
            .AppendLine("{");
        if (loop != null)
        {
            if (loop.Declaration is not { Variables.Count: 1 } declaration || loop.Condition == null ||
                loop.Incrementors.Count != 1 || loop.Initializers.Count != 0 ||
                work.SelectMany(s => s.DescendantNodesAndSelf()).OfType<YieldStatementSyntax>().Count() != 1 ||
                (loop.Statement is BlockSyntax block ? block.Statements.LastOrDefault() : loop.Statement)
                     is not YieldStatementSyntax { Expression: { } value })
                return null;
            code.AppendLine("if (__position == 0) {").Append(setup);
            foreach (var statement in work.Take(work.Count - 1))
                code.AppendLine(statement.ToString());
            code.AppendLine($"{declaration.Variables[0]};")
                .AppendLine("__position = 1;")
                .AppendLine($"}} else {{ {loop.Incrementors[0]}; }}")
                .AppendLine($"if (!({loop.Condition})) {end}");
            if (loop.Statement is BlockSyntax scope)
            {
                foreach (var statement in scope.Statements.Take(scope.Statements.Count - 1))
                {
                    if (statement != yield)
                    {
                        code.AppendLine(statement.ToString());
                        continue;
                    }
                    if (statement is IfStatementSyntax conditional)
                        code.AppendLine($"if ({conditional.Condition})");
                    code.AppendLine("return SuspendProducer(global::System.Threading.Tasks.Task.Yield());");
                    if (statement is IfStatementSyntax)
                        code.AppendLine("return new(ResumeProducer());");
                    code.AppendLine("}")
                        .AppendLine("protected override bool ResumeProducer() {");
                    emit = "return true;";
                }
            }
            code.AppendLine($"__value = {value}; {emit}");
        }
        else
        {
            var position = 0;
            code.AppendLine("switch (__position) { case 0:").Append(setup);
            foreach (var statement in work)
            {
                if (statement is YieldStatementSyntax { Expression: { } value })
                {
                    position++;
                    code.AppendLine($"__value = {value}; __position = {position}; {emit}")
                        .AppendLine($"case {position}:");
                }
                else if (statement.DescendantNodesAndSelf().OfType<YieldStatementSyntax>().Any())
                    return null;
                else
                    code.AppendLine(statement.ToString());
            }
            if (position == 0)
                return null;
            code.AppendLine(end + " }").AppendLine(end);
        }
        code.AppendLine("}");
        if (guarded?.Finally is { } cleanup)
        {
            var suspended = HasAwait(cleanup);
            code.AppendLine("private bool __entered;");
            if (suspended)
                code.AppendLine($"[{Builders}AsyncMethodBuilder(typeof({Builders}PoolingAsyncValueTaskMethodBuilder))]");
            code.AppendLine($"protected override {(suspended ? "async " : "")}{TaskType} DisposeProducerAsync() {{")
                .AppendLine("if (__entered) " + cleanup.Block);
            if (!suspended)
                code.AppendLine("return default;");
            code.AppendLine("}");
            _reset.AppendLine("__entered = false;");
        }
        return code.AppendLine("protected override void ClearProducer() {")
            .AppendLine("__position = 0; __value = default!;")
            .Append(_reset).AppendLine("}").ToString();
    }

    private static bool IsYield(StatementSyntax statement)
    {
        if (statement is IfStatementSyntax { Else: null } conditional)
            statement = conditional.Statement;
        if (statement is BlockSyntax { Statements.Count: 1 } block)
            statement = block.Statements[0];
        return statement is ExpressionStatementSyntax { Expression: AwaitExpressionSyntax };
    }

    private static bool HasAwait(SyntaxNode node) => node.DescendantNodesAndSelf().OfType<AwaitExpressionSyntax>().Any();
}
