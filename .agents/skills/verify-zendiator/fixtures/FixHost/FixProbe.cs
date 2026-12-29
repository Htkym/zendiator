using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Host.Mef;
using Microsoft.CodeAnalysis.Text;
using System.Composition.Hosting;

internal static class FixProbe
{
    public static async Task<int> RunAsync(string itemsPath, string sourcePath, string controlPath,
        string afterPath, string reportPath)
    {
        using var items = JsonDocument.Parse(await File.ReadAllTextAsync(itemsPath));
        var resolved = items.RootElement.GetProperty("Items");
        var references = resolved.GetProperty("ReferencePath").EnumerateArray()
            .Select(item => MetadataReference.CreateFromFile(item.GetProperty("FullPath").GetString()!)).ToArray();
        var analyzers = resolved.GetProperty("Analyzer").EnumerateArray()
            .Select(item => item.GetProperty("FullPath").GetString()!).ToArray();
        var generatorPath = analyzers.Single(path => Path.GetFileName(path) == "Zendiator.SourceGenerator.dll");
        var fixPath = analyzers.Single(path => Path.GetFileName(path) == "Zendiator.CodeFixes.dll");
        var generator = new AnalyzerFileReference(generatorPath, new PackageLoader());
        generator.AnalyzerLoadFailed += (_, failure) => throw new InvalidOperationException(failure.Message);
        var migrationPath = analyzers.Single(path => Path.GetFileName(path) == "Zendiator.CodeFixes.Analyzers.dll");
        var migration = new AnalyzerFileReference(migrationPath, new PackageLoader());
        Check(migration.GetAnalyzers(LanguageNames.CSharp).Single().SupportedDiagnostics.Single() is
            { Id: "ZEN2003", DefaultSeverity: DiagnosticSeverity.Info }, "Missing MediatR migration analyzer");
        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(fixPath);
        using var composition = new ContainerConfiguration().WithAssembly(assembly).CreateContainer();
        var providers = composition.GetExports<CodeFixProvider>().ToArray();
        Check(providers.SelectMany(p => p.FixableDiagnosticIds).Order().SequenceEqual(["ZEN0035", "ZEN2001", "ZEN2002", "ZEN2003", "ZEN2010", "ZEN2030"]), "Missing v2 provider");
        var provider = providers.Single(p => p.FixableDiagnosticIds.Contains("ZEN0035"));
        Check(provider.GetType().Assembly == assembly, "Wrong code-fix export assembly");
        Check(provider.FixableDiagnosticIds.SequenceEqual(["ZEN0035"]), "Unexpected diagnostic ID contract");
        var scopes = provider.GetFixAllProvider()!.GetSupportedFixAllScopes().ToArray();
        Check(scopes.ToHashSet().SetEquals([FixAllScope.Document, FixAllScope.Project, FixAllScope.Solution]), "Unexpected Fix All scope");
        var missing = providers.Single(p => p.FixableDiagnosticIds.Contains("ZEN2001"));
        Check(scopes.ToHashSet().SetEquals(missing.GetFixAllProvider()!.GetSupportedFixAllScopes()), "Missing handler Fix All scope");

        var csharpWorkspace = Assembly.Load("Microsoft.CodeAnalysis.CSharp.Workspaces");
        var workspaceServices = MefHostServices.Create(MefHostServices.DefaultAssemblies.Append(csharpWorkspace).Distinct());
        var parse = new CSharpParseOptions(LanguageVersion.CSharp14)
            .WithFeatures([new KeyValuePair<string, string>("InterceptorsNamespaces", "Zendiator.Generated.Interceptors")]);
        using var workspace = new AdhocWorkspace(workspaceServices);
        var project = workspace.AddProject("PackagedConsumer", LanguageNames.CSharp)
            .WithMetadataReferences(references)
            .WithParseOptions(parse)
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.ConsoleApplication,
                nullableContextOptions: NullableContextOptions.Enable))
            .AddAnalyzerReference(generator);
        Check(workspace.TryApplyChanges(project.Solution), "Workspace refused the project inputs");
        workspace.AddDocument(project.Id, "GlobalUsings.cs", SourceText.From(
            "global using System; global using System.Collections.Generic; global using System.Threading; global using System.Threading.Tasks;"));
        var initial = await File.ReadAllTextAsync(sourcePath);
        var control = await File.ReadAllTextAsync(controlPath);
        var documentId = DocumentId.CreateNewId(project.Id);
        var solution = workspace.CurrentSolution.AddDocument(documentId, "Program.cs", SourceText.From(initial), filePath: sourcePath);
        Check(workspace.TryApplyChanges(solution), "Workspace refused the consumer source");

        var document = workspace.CurrentSolution.GetDocument(documentId)!;
        var before = await Generate(document, generator, parse);
        var diagnostic = before.Diagnostics.Single(d => d.Id == "ZEN0035");
        Console.WriteLine(JsonSerializer.Serialize(new { step = "before", diagnostic = Describe(diagnostic), before.Errors }));
        Check(initial.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length)
              == "AddNumbersHandler", "Diagnostic points to a different handler");
        var action = (await GetActions(provider, document, diagnostic)).Single();
        Check(action.Title == "Add Handler attribute", "Unexpected code action");
        var operation = (await action.GetOperationsAsync(CancellationToken.None)).OfType<ApplyChangesOperation>().Single();
        Check(workspace.TryApplyChanges(operation.ChangedSolution), "Workspace rejected the code action's edit");
        document = workspace.CurrentSolution.GetDocument(documentId)!;
        var changedText = (await document.GetTextAsync()).ToString();
        var newline = initial.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var expected = initial.Replace("public sealed class AddNumbersHandler",
            "[global::Zendiator.HandlerAttribute]" + newline + "public sealed class AddNumbersHandler", StringComparison.Ordinal);
        Check(changedText != initial && changedText == expected, "Code action did not produce exactly the expected insertion");
        var after = await Generate(document, generator, parse);
        Console.WriteLine(JsonSerializer.Serialize(new { step = "after", action.Title, action.EquivalenceKey, operation = operation.GetType().FullName, after.Errors, after.HintNames }));
        Check(after.Diagnostics.All(d => d.Id != "ZEN0035") && after.Errors.Length == 0 && after.HintNames.Length != 0,
            "The edited consumer did not regenerate cleanly");
        await File.WriteAllTextAsync(afterPath, changedText);

        Check(workspace.TryApplyChanges(document.WithText(SourceText.From(control)).Project.Solution), "Workspace rejected the unsupported control");
        document = workspace.CurrentSolution.GetDocument(documentId)!;
        var negative = await Generate(document, generator, parse);
        var unsupported = negative.Diagnostics.Single(d => d.Id == "ZEN2000");
        var negativeActions = await GetActions(provider, document, unsupported);
        Console.WriteLine(JsonSerializer.Serialize(new { step = "control", diagnostic = Describe(unsupported), actions = negativeActions.Count }));
        Check(unsupported.GetMessage().Contains("ClosedServiceCache", StringComparison.Ordinal) &&
              negativeActions.Count == 0 &&
              (await workspace.CurrentSolution.GetDocument(documentId)!.GetTextAsync()).ToString() == control,
              "Unexpected action or source change for the unsupported cache control");

        var result = new
        {
            runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            workspace = workspace.GetType().FullName,
            hostAssemblies = new[] { typeof(Compilation).Assembly, typeof(CSharpCompilation).Assembly, typeof(Workspace).Assembly, csharpWorkspace, typeof(ContainerConfiguration).Assembly }
                .Select(item => new { item.FullName, item.Location, item.ManifestModule.ModuleVersionId }).ToArray(),
            provider = new { type = provider.GetType().FullName, assembly.FullName, assembly.Location, assembly.ManifestModule.ModuleVersionId, diagnosticIds = provider.FixableDiagnosticIds, fixAllScopes = scopes.Select(s => s.ToString()) },
            migration = new { location = migrationPath, id = "ZEN2003" },
            generator = new { location = generator.FullPath, type = generator.GetGenerators(LanguageNames.CSharp).Single().GetGeneratorType().FullName },
            before = new { diagnostic = Describe(diagnostic), before.Errors },
            edit = new { action.Title, action.EquivalenceKey, operation = operation.GetType().FullName, exactAttributeInsertion = true },
            after = new { diagnostics = after.Diagnostics.Select(Describe), after.Errors, after.HintNames },
            control = new { diagnostic = Describe(unsupported), actions = negativeActions.Count, sourceUnchanged = true }
        };
        await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    private static async Task<(Diagnostic[] Diagnostics, string[] Errors, string[] HintNames)> Generate(
        Document document, AnalyzerFileReference generator, CSharpParseOptions parse)
    {
        var plain = document.Project.WithAnalyzerReferences([]);
        var compilation = (await plain.GetCompilationAsync())!;
        Check(compilation.SyntaxTrees.Contains((await document.GetSyntaxTreeAsync())!), "Generator must diagnose the workspace document's actual syntax tree");
        var driver = CSharpGeneratorDriver.Create(generator.GetGenerators(LanguageNames.CSharp), parseOptions: parse)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        return (diagnostics.ToArray(),
            output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()).ToArray(),
            driver.GetRunResult().Results.SelectMany(run => run.GeneratedSources).Select(source => source.HintName).ToArray());
    }

    private static async Task<List<CodeAction>> GetActions(CodeFixProvider provider, Document document, Diagnostic diagnostic)
    {
        var actions = new List<CodeAction>();
        await provider.RegisterCodeFixesAsync(new CodeFixContext(document, diagnostic,
            (action, _) => actions.Add(action), CancellationToken.None));
        return actions;
    }

    private static object Describe(Diagnostic diagnostic) => new
    {
        diagnostic.Id,
        severity = diagnostic.Severity.ToString(),
        message = diagnostic.GetMessage(),
        location = diagnostic.Location.GetLineSpan().ToString(),
        locations = diagnostic.AdditionalLocations.Select(location => location.GetLineSpan().ToString()),
        diagnostic.Properties
    };

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class PackageLoader : IAnalyzerAssemblyLoader
    {
        public void AddDependencyLocation(string fullPath) { }

        public Assembly LoadFromPath(string fullPath) => AssemblyLoadContext.Default.LoadFromAssemblyPath(fullPath);
    }
}
