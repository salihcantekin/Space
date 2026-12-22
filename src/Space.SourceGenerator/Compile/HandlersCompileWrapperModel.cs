using System.Collections.Generic;
using System.Linq;

namespace Space.SourceGenerator.Compile;

internal static class ObjectNameExtensions
{
    internal static string Globalize(this string objectName)
    {
        return string.IsNullOrEmpty(objectName)
            ? objectName
            : objectName.StartsWith("global::")
                ? objectName
                : $"global::{objectName}";
    }
}

public class HandlersCompileWrapperModel
{
    private readonly HashSet<HandlersCompileModel> handlerCompileModels = [];
    private readonly HashSet<PipelineCompileModel> pipelineCompileModels = [];
    private readonly HashSet<GlobalPipelineCompileModel> globalPipelineCompileModels = [];
    private readonly HashSet<NotificationCompileModel> notificationCompileModels = [];
    private readonly HashSet<ModuleCompileModel> moduleCompileModels = [];

    // Indicates whether the root aggregator flag was explicitly provided via MSBuild property
    public bool HasExplicitRootFlag { get; set; }

    // Set by generator per-compilation
    public bool IsRootAggregator { get; set; }
    public string AssemblyName { get; set; }
    // Referenced libraries that use Space. The root loads them, because the compiler drops references whose types are never named.
    public string[] ReferencedSpaceAssemblies { get; set; } = [];

    public string SafeAssemblyName => Generators.DependencyInjectionGenerator.Sanitize(AssemblyName);

    public HashSet<HandlersCompileModel> Handlers => handlerCompileModels;

    public HashSet<NotificationCompileModel> Notifications => notificationCompileModels;

    public HashSet<ModuleCompileModel> ModuleCompileModels => moduleCompileModels;
    
    public HashSet<GlobalPipelineCompileModel> GlobalPipelineCompileModels => globalPipelineCompileModels;
    
    public IEnumerable<ModuleProviderCompileModel> ModuleProviders => ModuleCompileModels.Select(i => new ModuleProviderCompileModel(i.ModuleName)).Distinct();


    public string[] HandlerClassNames { get; private set; }
    public string[] PipelineClassNames { get; private set; }
    public string[] GlobalPipelineClassNames { get; private set; }
    public string[] NotificationClassNames { get; private set; }

    public HashSet<string> AllHandlersName { get; private set; }

    // Ordered handlers for registration (default handlers last per Req/Res)
    public List<HandlersCompileModel> OrderedHandlers { get; private set; }

    // Global pipelines are not attached to handlers here: handlers can be in other assemblies,
    // so the registry matches them when handlers are registered.
    public List<GlobalPipelineCompileModel> OrderedGlobalPipelines { get; private set; } = [];

    // Helper usage flags - now simplified since we use SpaceRegistrationHelpers
    public bool NeedsVT { get; private set; }

    public void AddRangeHandlerAttribute(IEnumerable<HandlersCompileModel> models)
    {
        foreach (var model in models)
        {
            handlerCompileModels.Add(model);
        }
    }

    public void AddRangeModuleAttribute(IEnumerable<ModuleCompileModel> models)
    {
        foreach (var model in models)
        {
            AddModuleAttribute(model);
        }
    }

    public void AddModuleAttribute(ModuleCompileModel model)
    {
        moduleCompileModels.Add(model);
    }

    public void AddRangePipelineAttribute(IEnumerable<PipelineCompileModel> models)
    {
        foreach (var model in models)
        {
            pipelineCompileModels.Add(model);
        }
    }

    public void AddRangeGlobalPipelineAttribute(IEnumerable<GlobalPipelineCompileModel> models)
    {
        foreach (var model in models)
        {
            // Manual deduplication using key fields since record Equals includes all properties
            var isDuplicate = globalPipelineCompileModels.Any(existing =>
                existing.ClassFullName == model.ClassFullName &&
                existing.MethodName == model.MethodName &&
                existing.RequestParameterTypeName == model.RequestParameterTypeName &&
                existing.ReturnTypeName == model.ReturnTypeName &&
                existing.Order == model.Order &&
                existing.ExecutionStage == model.ExecutionStage);
            
            if (!isDuplicate)
            {
                globalPipelineCompileModels.Add(model);
            }
        }
    }

    public void AddRangeNotificationAttribute(IEnumerable<NotificationCompileModel> models)
    {
        foreach (var model in models)
        {
            notificationCompileModels.Add(model);
        }
    }

    public HandlersCompileWrapperModel Build()
    {
        // Attach pipelines + modules to handlers
        foreach (var handlerCompileModel in handlerCompileModels)
        {
            var pipelineNameMatch = pipelineCompileModels
                .Where(p => p.HandlerName == handlerCompileModel.HandlerName);

            var pipelineTypeMatch = pipelineCompileModels
                .Where(p => p.ReturnTypeName == handlerCompileModel.ReturnTypeName
                         && p.RequestParameterTypeName == handlerCompileModel.RequestParameterTypeName);

            var pipelineAllMatches = pipelineNameMatch
                .Union(pipelineTypeMatch)
                .Distinct()
                .OrderBy(i => i.Order);

            handlerCompileModel.PipelineCompileModels = [.. pipelineAllMatches];

            var moduleTypeMatch = moduleCompileModels
                .Where(c => (c.ResponseType.Contains(handlerCompileModel.ReturnTypeName) || handlerCompileModel.ReturnTypeName.Contains(c.ResponseType)) &&
                            c.RequestType == handlerCompileModel.RequestParameterTypeName &&
                            c.MethodName == handlerCompileModel.MethodName &&
                            c.ClassFullName == handlerCompileModel.ClassFullName);

            handlerCompileModel.ModuleCompileModels = [.. moduleTypeMatch];

            // Determine optimal execution mode based on pipeline configuration
            handlerCompileModel.ExecutionMode = ComputeExecutionMode(handlerCompileModel);
        }

        HandlerClassNames = [.. handlerCompileModels
            .Select(m => m.ClassFullName.Globalize())
            .Where(c => !string.IsNullOrEmpty(c))
            .Distinct()];

        PipelineClassNames = [.. pipelineCompileModels
            .Select(m => m.ClassFullName.Globalize())
            .Except(HandlerClassNames)
            .Distinct()];

        GlobalPipelineClassNames = [.. globalPipelineCompileModels
            .Select(m => m.ClassFullName.Globalize())
            .Except(HandlerClassNames)
            .Except(PipelineClassNames)
            .Distinct()];

        NotificationClassNames = [.. notificationCompileModels
            .Select(i => i.ClassFullName.Globalize())
            .Except(HandlerClassNames)
            .Except(PipelineClassNames)
            .Except(GlobalPipelineClassNames)
            .Distinct()];

        AllHandlersName = [.. HandlerClassNames
                                .Union(PipelineClassNames)
                                .Union(GlobalPipelineClassNames)
                                .Union(NotificationClassNames)];

        // Compute ordered handlers: non-default first, then default within each (Req, Res)
        OrderedHandlers = [.. handlerCompileModels
            .GroupBy(h => (h.RequestParameterTypeName, h.ReturnTypeName))
            .SelectMany(g => g.OrderBy(h => h.IsDefault ? 1 : 0))];

        // Type-specific pipelines come before generic ones when their order is equal.
        OrderedGlobalPipelines = [.. globalPipelineCompileModels
            .Where(gp => !gp.IsUnsupportedGeneric)
            .OrderBy(gp => gp.ExecutionStage)
            .ThenBy(gp => gp.Order)
            .ThenBy(gp => gp.IsGeneric ? 1 : 0)];

        // Only need VT flag now since other helpers are in SpaceRegistrationHelpers
        NeedsVT = handlerCompileModels.Any(h => !h.IsValueTask) || 
                  pipelineCompileModels.Any(p => !p.IsValueTask) || 
                  globalPipelineCompileModels.Any(gp => !gp.IsValueTask);

        return this;
    }

    /// <summary>
    /// Determines the optimal execution mode for a handler at compile-time.
    /// </summary>
    private static HandlerExecutionMode ComputeExecutionMode(HandlersCompileModel h)
    {
        int handlerPipelines = h.PipelineCompileModels.Length;
        int modules = h.ModuleCompileModels.Length;

        // Has modules -> Generic mode
        if (modules > 0)
            return HandlerExecutionMode.Generic;

        // No pipelines -> Pure mode
        if (handlerPipelines == 0)
            return HandlerExecutionMode.Pure;

        // Optimized pipeline counts
        if (handlerPipelines == 1)
            return HandlerExecutionMode.SinglePipeline;

        if (handlerPipelines == 2)
            return HandlerExecutionMode.TwoPipelines;

        if (handlerPipelines == 3)
            return HandlerExecutionMode.ThreePipelines;

        // 4+ pipelines
        return HandlerExecutionMode.Generic;
    }
}

