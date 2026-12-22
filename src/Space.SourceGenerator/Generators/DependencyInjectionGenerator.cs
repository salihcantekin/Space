using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Scriban;
using Space.SourceGenerator.Compile;
using Space.SourceGenerator.Helpers;
using System.Text;

namespace Space.SourceGenerator.Generators;

internal class DependencyInjectionGenerator
{
    private const string dependencyInjectionFilePath = "Resources/DependencyInjectionExtensions.scr";
    private const string assemblyRegistrationFilePath = "Resources/AssemblyRegistration.scr"; // new
    private const string globalPipelinesFilePath = "Resources/GlobalPipelines.scr";

    public static void Generate(SourceProductionContext spc, HandlersCompileWrapperModel model)
    {
        string templatePath = model.IsRootAggregator ? dependencyInjectionFilePath : assemblyRegistrationFilePath;
        var hintName = model.IsRootAggregator ? "DependencyInjectionExtensions.g.cs" : $"SpaceAssemblyRegistration_{model.SafeAssemblyName}.g.cs";
        AddSource(spc, model, templatePath, hintName);

        if (model.OrderedGlobalPipelines.Count > 0)
            AddSource(spc, model, globalPipelinesFilePath, $"SpaceGlobalPipelines_{model.SafeAssemblyName}.g.cs");
    }

    private static void AddSource(SourceProductionContext spc, HandlersCompileWrapperModel model, string templatePath, string hintName)
    {
        var template = Template.Parse(EmbeddedResource.GetContent(templatePath), templatePath);
        spc.AddSource(hintName, SourceText.From(template.Render(model, member => member.Name), Encoding.UTF8));
    }

    internal static string Sanitize(string assemblyName)
    {
        if (string.IsNullOrEmpty(assemblyName)) return "Unknown";
        var sb = new StringBuilder(assemblyName.Length);
        foreach (var ch in assemblyName)
        {
            sb.Append(char.IsLetterOrDigit(ch) ? ch : '_');
        }
        return sb.ToString();
    }
}
