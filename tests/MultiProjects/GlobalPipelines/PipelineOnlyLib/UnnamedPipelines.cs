using GlobalPipelines.SharedLib;
using Space.Abstraction.Attributes;
using Space.Abstraction.Context;

namespace GlobalPipelines.PipelineOnlyLib;

// No other project names a type of this library, so only the root's own loading brings it in
public class UnnamedPipelines
{
    [GlobalPipeline(Order = 40)]
    public ValueTask<TResponse> ResponseFirst<TResponse, TRequest>(PipelineContext<TRequest> ctx, PipelineDelegate<TRequest, TResponse> next)
        where TRequest : ITraced
    {
        ctx.Request.Trace.Add("unnamed");
        return next(ctx);
    }
}
