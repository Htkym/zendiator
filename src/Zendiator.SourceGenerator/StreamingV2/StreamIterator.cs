using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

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
    private string? _reason;
    private string _outerCleanup = "", _innerCleanup = "", _iterationCleanup = "";
    private bool _yields, _asyncDispose, _asyncIteration;

    internal static string? TryConvert(IMethodSymbol method, Compilation compilation, out string? reason, out bool contextFree,
        CancellationToken cancellationToken)
    {
        contextFree = false;
        reason = "Expected an async iterator declared in the current compilation.";
        if (!method.IsAsync || method.DeclaringSyntaxReferences.Length != 1 ||
            method.DeclaringSyntaxReferences[0].GetSyntax(cancellationToken) is not MethodDeclarationSyntax { Body: { } body } ||
            !compilation.ContainsSyntaxTree(body.SyntaxTree))
            return null;
        reason = "The iterator must be static or non-virtual on a sealed handler.";
        if (method.IsVirtual || method.IsAbstract || method.IsOverride || !method.IsStatic && !method.ContainingType.IsSealed)
            return null;
        reason = "Expected a non-generic IAsyncEnumerable<T> handler with a request and optional CancellationToken.";
        if (method.IsGenericMethod || method.ContainingType.IsGenericType ||
            method.MethodKind != MethodKind.Ordinary ||
            method.Parameters.Length is not (1 or 2) ||
            method.Parameters.Length == 2 && method.Parameters[1].Type.ToDisplayString() != "System.Threading.CancellationToken" ||
            method.ReturnType is not INamedTypeSymbol { TypeArguments.Length: 1 } result ||
            !SymbolEqualityComparer.Default.Equals(result.OriginalDefinition, compilation.GetTypeByMetadataName("System.Collections.Generic.IAsyncEnumerable`1")))
            return null;

        var model = compilation.GetSemanticModel(body.SyntaxTree);
        reason = "The iterator contains directives or compilation errors.";
        if (body.ContainsDirectives || body.ContainsDiagnostics ||
            model.GetDiagnostics(body.Span, cancellationToken).Any(d => d.Severity == DiagnosticSeverity.Error))
            return null;
        var converter = new StreamIterator(model, cancellationToken);
        foreach (var parameter in method.Parameters)
            converter.AddField(parameter, parameter.Type);
        foreach (var node in body.DescendantNodes())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node is AwaitExpressionSyntax awaitExpression &&
                model.GetSymbolInfo(awaitExpression.Expression, cancellationToken).Symbol is IMethodSymbol methodSymbol &&
                IsTaskYield(methodSymbol))
                converter._yields = true;
            if (node is VariableDeclaratorSyntax variable)
            {
                reason = "Iterator locals need an initializer and cannot be const or by reference.";
                if (variable.Initializer == null || model.GetDeclaredSymbol(variable, cancellationToken) is not ILocalSymbol local ||
                    local.IsConst || local.RefKind != RefKind.None)
                    return null;
                var type = local.Type;
                if (local.IsUsing && type.IsReferenceType &&
                    model.GetTypeInfo(variable.Initializer.Value, cancellationToken).ConvertedNullability.FlowState == NullableFlowState.NotNull)
                    type = type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
                converter.AddField(local, type);
            }
            else if (((node as ForStatementSyntax)?.Condition ?? (node as WhileStatementSyntax)?.Condition) is { } condition &&
                model.GetTypeInfo(condition, cancellationToken).Type?.SpecialType != SpecialType.System_Boolean)
            {
                reason = "The loop condition must be a Boolean expression.";
                return null;
            }
            else if (node is LocalDeclarationStatementSyntax { Declaration.Variables.Count: not 1 })
            {
                reason = "Declare one iterator local at a time.";
                return null;
            }
            else if (node is not (BlockSyntax or TryStatementSyntax or FinallyClauseSyntax or
                YieldStatementSyntax or ForStatementSyntax or WhileStatementSyntax or IfStatementSyntax or ElseClauseSyntax or
                LocalDeclarationStatementSyntax or VariableDeclarationSyntax or EqualsValueClauseSyntax or
                ExpressionStatementSyntax or ThrowStatementSyntax or AssignmentExpressionSyntax or
                PostfixUnaryExpressionSyntax or PrefixUnaryExpressionSyntax or BinaryExpressionSyntax or
                AwaitExpressionSyntax or InvocationExpressionSyntax or MemberAccessExpressionSyntax or
                IdentifierNameSyntax or PredefinedTypeSyntax or LiteralExpressionSyntax or CastExpressionSyntax or
                ParenthesizedExpressionSyntax or ArgumentListSyntax or ArgumentSyntax or ObjectCreationExpressionSyntax or
                IsPatternExpressionSyntax or UnaryPatternSyntax or ConstantPatternSyntax or
                ConditionalExpressionSyntax or ConditionalAccessExpressionSyntax or MemberBindingExpressionSyntax))
            {
                reason = $"Unsupported iterator syntax: {node.Kind()}.";
                return null;
            }
        }

        var rewritten = (BlockSyntax)converter.Visit(body)!;
        var safe = converter._reason == null && ContextFree(model.GetOperation(body, cancellationToken));
        var code = converter._reason == null ? converter.Emit(rewritten, result.TypeArguments[0], safe) : null;
        reason = converter._reason;
        contextFree = code != null && safe;
        return code;
    }

    internal static bool ContextFreeCallback(IMethodSymbol method, Compilation compilation) =>
        !method.IsVirtual && !method.IsOverride && method.ContainingType.StaticConstructors.IsEmpty &&
        method.Parameters.Skip(1).All(p => p.Type.SpecialType is >= SpecialType.System_Boolean and <= SpecialType.System_Decimal ||
            p.Type.ToDisplayString() == "System.Threading.CancellationToken") &&
        method.DeclaringSyntaxReferences.Length == 1 &&
        method.DeclaringSyntaxReferences[0].GetSyntax() is MethodDeclarationSyntax declaration &&
        compilation.ContainsSyntaxTree(declaration.SyntaxTree) &&
        ContextFree(compilation.GetSemanticModel(declaration.SyntaxTree).GetOperation(declaration));

    private static bool ContextFree(IOperation? body) => body != null && body.DescendantsAndSelf().All(static operation =>
        operation.Type?.TypeKind != TypeKind.Dynamic && IsSafe(operation));

    private static bool IsTaskYield(IMethodSymbol method) => method is { Name: "Yield", IsStatic: true } &&
        method.ContainingType.ToDisplayString() == "System.Threading.Tasks.Task";

    private static bool IsSafe(IOperation operation) => operation switch
    {
        IMethodBodyOperation or IBlockOperation or IExpressionStatementOperation or IReturnOperation or ITryOperation or
        IConditionalOperation or ILoopOperation or IVariableDeclarationGroupOperation or IVariableDeclarationOperation or
        IVariableDeclaratorOperation or IVariableInitializerOperation or IParameterReferenceOperation or ILocalReferenceOperation or
        ILiteralOperation or ISimpleAssignmentOperation or IInstanceReferenceOperation or
        IFieldReferenceOperation { Field.IsStatic: false } or IParenthesizedOperation => true,
        IConversionOperation conversion => !conversion.Conversion.IsUserDefined,
        IUnaryOperation unary => unary.OperatorMethod == null,
        IBinaryOperation binary => binary.OperatorMethod == null && binary.Type?.SpecialType != SpecialType.System_String,
        IIncrementOrDecrementOperation increment => increment.OperatorMethod == null,
        ICompoundAssignmentOperation compound => compound.OperatorMethod == null && compound.Type?.SpecialType != SpecialType.System_String &&
            !compound.InConversion.IsUserDefined && !compound.OutConversion.IsUserDefined,
        IPropertyReferenceOperation { Property: { IsStatic: false, IsVirtual: false, IsAbstract: false, IsOverride: false } property } =>
            property.DeclaringSyntaxReferences.Length == 1 && property.DeclaringSyntaxReferences[0].GetSyntax() switch
            {
                ParameterSyntax => true,
                PropertyDeclarationSyntax { AccessorList: { } list } => list.Accessors.All(a => a.Body == null && a.ExpressionBody == null),
                _ => false
            },
        IAwaitOperation { Operation: IInvocationOperation invocation } => IsTaskYield(invocation.TargetMethod),
        IInvocationOperation call => IsTaskYield(call.TargetMethod) || call.TargetMethod.Name == "ThrowIfCancellationRequested" &&
            call.TargetMethod.ContainingType.ToDisplayString() == "System.Threading.CancellationToken",
        _ => false
    };

    private void AddField(ISymbol symbol, ITypeSymbol type)
    {
        if (type.IsRefLikeType || type.IsAnonymousType || type.TypeKind is TypeKind.Dynamic or TypeKind.Error ||
            !model.Compilation.IsSymbolAccessibleWithin(type, model.Compilation.Assembly))
            _reason ??= $"The local '{symbol.Name}' cannot be stored on a pooled cursor.";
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
            _reason ??= $"The member '{node.Identifier.ValueText}' is inaccessible or cannot be rebound on a pooled cursor.";
            return node;
        }
        if (node.Parent is MemberAccessExpressionSyntax member && member.Name == node || node.Parent is MemberBindingExpressionSyntax)
            return node;
        if (symbol is INamedTypeSymbol type)
            return SyntaxFactory.ParseTypeName(type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).WithTriviaFrom(node);

        _reason ??= $"The handler member '{node.Identifier.ValueText}' requires the original handler instance.";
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
        var assignment = SyntaxFactory.ExpressionStatement(SyntaxFactory.AssignmentExpression(SyntaxKind.SimpleAssignmentExpression,
            SyntaxFactory.IdentifierName(declaration.Identifier), declaration.Initializer!.Value));
        if (node.UsingKeyword.IsKind(SyntaxKind.None))
            return assignment;
        var async = node.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword);
        var type = ((ILocalSymbol)model.GetDeclaredSymbol(node.Declaration.Variables[0], cancellationToken)!).Type;
        var contract = async ? "System.IAsyncDisposable" : "System.IDisposable";
        if (type.ToDisplayString().TrimEnd('?') != contract && !type.AllInterfaces.Any(i => i.ToDisplayString() == contract))
        {
            _reason ??= $"The using resource must implement {contract}.";
            return assignment;
        }
        var name = declaration.Identifier.ValueText;
        var acquired = name + "Acquired";
        _fields.AppendLine($"private bool {acquired};");
        var release = async
            ? $"await global::Zendiator.ZendiatorRuntime.ReleaseAsync({name}!).ConfigureAwait(false);"
            : $"global::Zendiator.ZendiatorRuntime.Release({name}!);";
        release = $"if ({acquired}) {{ {acquired} = false; {release} }}";
        _asyncDispose |= async;
        switch (node.Parent?.Parent)
        {
            case MethodDeclarationSyntax:
                _outerCleanup = Unwind(release, _outerCleanup);
                break;
            case TryStatementSyntax:
                _innerCleanup = Unwind(release, _innerCleanup);
                break;
            case ForStatementSyntax or WhileStatementSyntax:
                _iterationCleanup = Unwind(release, _iterationCleanup);
                _asyncIteration |= async;
                break;
            default:
                _reason ??= "Declare the using resource at method, try or loop scope.";
                break;
        }
        return SyntaxFactory.Block(assignment, SyntaxFactory.ParseStatement(acquired + " = true;"));
    }

    private static string Unwind(string inner, string outer) =>
        inner.Length == 0 ? outer : outer.Length == 0 ? inner : $"try {{ {inner} }} finally {{ {outer} }}";

    private string? Reject(string reason)
    {
        _reason = reason;
        return null;
    }

    private string? Emit(BlockSyntax body, ITypeSymbol item, bool contextFree)
    {
        var statements = body.Statements;
        if (statements.Count == 0)
            return Reject("The iterator body is empty.");
        var guarded = statements.Last() as TryStatementSyntax;
        var work = guarded?.Block.Statements ?? statements;
        if (work.Count == 0 || work.SelectMany(s => s.DescendantNodesAndSelf()).OfType<TryStatementSyntax>().Any())
            return Reject("Only a single trailing try/finally can wrap the iterator.");
        var loop = work.Last() is ForStatementSyntax or WhileStatementSyntax ? work.Last() : null;
        if (body.DescendantNodes().Any(other => other is ForStatementSyntax or WhileStatementSyntax && other != loop) ||
            loop == null && work.Last() is not YieldStatementSyntax)
            return Reject("Expected a trailing for or while loop, or a sequence ending with yield return.");
        var setup = new StringBuilder("__local0 = Request;\n");
        if (_locals.Keys.OfType<IParameterSymbol>().Count() > 1)
            setup.AppendLine("__local1 = Token;");
        if (guarded != null)
        {
            if (guarded.Finally == null || statements.Take(statements.Count - 1)
                .Any(s => s.DescendantNodesAndSelf().OfType<YieldStatementSyntax>().Any()))
                return Reject("All yields must be inside the trailing try/finally.");
            foreach (var statement in statements.Take(statements.Count - 1))
                setup.AppendLine(statement.ToString());
            setup.AppendLine("__entered = true;");
        }
        var code = new StringBuilder();
        var output = item.ToDisplayString(NameFormat);
        var current = "__value";
        code.Append(_fields).AppendLine("private int __position;");
        var loopBody = (loop as ForStatementSyntax)?.Statement ?? (loop as WhileStatementSyntax)?.Statement;
        var parts = loopBody is BlockSyntax block ? block.Statements :
            loopBody == null ? default : SyntaxFactory.SingletonList(loopBody);
        var head = parts.TakeWhile(s => !s.IsKind(SyntaxKind.YieldReturnStatement)).ToArray();
        var yield = _yields && !_asyncIteration && body.DescendantNodes().OfType<AwaitExpressionSyntax>().Count() == 1 ?
            head.SingleOrDefault(IsYield) : null;
        var async = _asyncIteration || yield == null && (work.Any(HasAwait) || guarded != null && statements.Take(statements.Count - 1).Any(HasAwait));
        var inline = !async && contextFree && loop != null;
        var end = async || inline ? "return false;" : "return new(false);";
        var emit = async || inline ? "return true;" : "return new(true);";
        if (inline)
        {
            code.AppendLine($"[{Builders}MethodImpl({Builders}MethodImplOptions.AggressiveInlining)]")
                .AppendLine("protected override bool TryAdvanceInline() { while (IteratorStep(false, out _)) {")
                .AppendLine("if (TryAcceptCurrent()) return true; Token.ThrowIfCancellationRequested(); } return false; }")
                .AppendLine($"private {TaskType}<bool> IteratorNextAsync() => IteratorStep(__position == 0, out var pending) ? new(true) : pending;")
                .AppendLine($"[{Builders}MethodImpl({Builders}MethodImplOptions.AggressiveInlining)]")
                .AppendLine($"private bool IteratorStep(bool initial, out {TaskType}<bool> pending) {{ pending = default;");
        }
        else
        {
            if (async)
                code.AppendLine($"[{Builders}AsyncMethodBuilder(typeof({Builders}PoolingAsyncValueTaskMethodBuilder<>))]");
            code.AppendLine($"private {(async ? "async " : "")}{TaskType}<bool> IteratorNextAsync()")
                .AppendLine("{");
        }
        if (loop != null)
        {
            if (parts.ElementAtOrDefault(head.Length) is not YieldStatementSyntax { Expression: { } value } ||
                work.SelectMany(s => s.DescendantNodesAndSelf()).OfType<YieldStatementSyntax>().Count() != 1 + parts.Count(IsBreak))
                return Reject("Expected one direct yield return per iteration and optional 'if (condition) yield break;' statements.");
            code.AppendLine(inline ? "if (initial) {" : "if (__position == 0) {").Append(setup);
            foreach (var statement in work.Take(work.Count - 1))
                code.AppendLine(statement.ToString());
            ExpressionSyntax condition;
            if (loop is ForStatementSyntax counting)
            {
                if (counting.Declaration is not { Variables.Count: 1 } declaration || counting.Condition == null ||
                    counting.Incrementors.Count != 1 || counting.Initializers.Count != 0)
                    return Reject("Expected one for-loop variable, a condition and one incrementor.");
                code.AppendLine($"{declaration.Variables[0]};");
                condition = counting.Condition;
            }
            else
                condition = ((WhileStatementSyntax)loop).Condition;
            code.AppendLine("__position = 1; } else {");
            foreach (var statement in parts.Skip(head.Length + 1))
                code.AppendLine(RewriteBreak(statement, end));
            code.AppendLine(_iterationCleanup);
            if (loop is ForStatementSyntax counted)
                code.AppendLine($"{counted.Incrementors[0]};");
            code.AppendLine("}");
            if (!condition.IsKind(SyntaxKind.TrueLiteralExpression))
                code.AppendLine($"if (!({condition})) {end}");
            foreach (var statement in head)
            {
                if (statement != yield)
                {
                    code.AppendLine(RewriteBreak(statement, end));
                    continue;
                }
                if (statement is IfStatementSyntax conditional)
                    code.AppendLine($"if ({conditional.Condition})");
                code.AppendLine(inline
                    ? "{ pending = SuspendProducer(global::System.Threading.Tasks.Task.Yield()); return false; }"
                    : "return SuspendProducer(global::System.Threading.Tasks.Task.Yield());");
                if (statement is IfStatementSyntax)
                    code.AppendLine(inline ? "return ResumeProducer();" : "return new(ResumeProducer());");
                code.AppendLine("}")
                    .AppendLine("protected override bool ResumeProducer() {");
                emit = "return true;";
                end = "return false;";
            }
            if (inline && value is IdentifierNameSyntax local && _locals.Any(pair =>
                pair.Value == local.Identifier.ValueText && pair.Key is ILocalSymbol source &&
                SymbolEqualityComparer.IncludeNullability.Equals(source.Type, item)))
                current = local.Identifier.ValueText;
            else
                code.AppendLine($"__value = {value};");
            code.AppendLine(emit);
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
                    return Reject("Only direct yield return statements are supported outside a loop.");
                else
                    code.AppendLine(statement.ToString());
            }
            if (position == 0)
                return Reject("The iterator has no yield return.");
            code.AppendLine(end + " }").AppendLine(end);
        }
        code.AppendLine("}");
        var dispose = Unwind(_iterationCleanup, _innerCleanup);
        if (guarded?.Finally is { } cleanup)
        {
            _asyncDispose |= HasAwait(cleanup);
            code.AppendLine("private bool __entered;");
            dispose = Unwind(dispose, "if (__entered) " + cleanup.Block);
            _reset.AppendLine("__entered = false;");
        }
        dispose = Unwind(dispose, _outerCleanup);
        if (dispose.Length != 0)
        {
            if (_asyncDispose)
                code.AppendLine($"[{Builders}AsyncMethodBuilder(typeof({Builders}PoolingAsyncValueTaskMethodBuilder))]");
            code.AppendLine($"protected override {(_asyncDispose ? "async " : "")}{TaskType} DisposeProducerAsync() {{")
                .AppendLine(dispose);
            if (!_asyncDispose)
                code.AppendLine("return default;");
            code.AppendLine("}");
        }
        if (current == "__value")
        {
            code.AppendLine($"private {output} __value = default!;");
            _reset.AppendLine("__value = default!;");
        }
        return code.AppendLine($"private {output} IteratorCurrent => {current};")
            .AppendLine("protected override void ClearProducer() {")
            .AppendLine("__position = 0;")
            .Append(_reset).AppendLine("}").ToString();
    }

    private static bool IsBreak(StatementSyntax statement) =>
        statement is IfStatementSyntax { Else: null } conditional &&
        (conditional.Statement is BlockSyntax { Statements.Count: 1 } block ? block.Statements[0] : conditional.Statement)
            .IsKind(SyntaxKind.YieldBreakStatement);

    private static string RewriteBreak(StatementSyntax statement, string end) =>
        IsBreak(statement) ? $"if ({((IfStatementSyntax)statement).Condition}) {end}" : statement.ToString();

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
