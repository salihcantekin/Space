using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Collections.Immutable;

namespace Space.Tests.Diagnostics;

[TestClass]
public class GlobalPipelineShapeTests
{
    private static (Compilation, ImmutableArray<Diagnostic>) Compile(string code)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(code);
        var refs = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location))
            .Cast<MetadataReference>()
            .ToList();

        var compilation = CSharpCompilation.Create(
            assemblyName: "InMemoryTest",
            syntaxTrees: [syntaxTree],
            references: refs,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        // Attach Space.SourceGenerator
        var generator = new Space.SourceGenerator.SpaceSourceGenerator();
        CSharpGeneratorDriver.Create(generator)
            .RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics);

        var allDiags = diagnostics.AddRange(updated.GetDiagnostics());
        return (updated, allDiags);
    }

    private static Diagnostic[] CompilePipeline(string method)
    {
        var (_, diagnostics) = Compile($$"""
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Space.Abstraction.Attributes;
            using Space.Abstraction.Context;

            public class Pipelines
            {
                [GlobalPipeline]
                {{method}} => next(ctx);
            }
            """);

        return [.. diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error || d.Id == "GLOBALPIPELINE030")];
    }

    [TestMethod]
    [DataRow("public ValueTask<TRes> P<TReq, TRes>(PipelineContext<TReq> ctx, PipelineDelegate<TReq, TRes> next)")]
    [DataRow("public ValueTask<TRes> P<TRes, TReq>(PipelineContext<TReq> ctx, PipelineDelegate<TReq, TRes> next)")]
    [DataRow("public ValueTask<TRes> P<TRes, TReq>(PipelineContext<TReq> ctx, PipelineDelegate<TReq, TRes> next) where TReq : class")]
    [DataRow("public ValueTask<int> P(PipelineContext<string> ctx, PipelineDelegate<string, int> next)")]
    public void SupportedShapes_Compile(string method)
        => Assert.IsEmpty(CompilePipeline(method));

    [TestMethod]
    [DataRow("public ValueTask<int> P<TReq>(PipelineContext<TReq> ctx, PipelineDelegate<TReq, int> next)")]
    [DataRow("public ValueTask<List<TRes>> P<TReq, TRes>(PipelineContext<TReq> ctx, PipelineDelegate<TReq, List<TRes>> next)")]
    [DataRow("public ValueTask<TRes> P<TReq, TRes, TOther>(PipelineContext<TReq> ctx, PipelineDelegate<TReq, TRes> next)")]
    public void ShapesThatMatchNoHandler_AreReported(string method)
    {
        var diagnostics = CompilePipeline(method);

        Assert.HasCount(1, diagnostics, string.Join("\n", diagnostics.Select(d => d.ToString())));
        Assert.AreEqual("GLOBALPIPELINE030", diagnostics[0].Id);
    }
}
