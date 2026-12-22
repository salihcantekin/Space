using Space.Abstraction.Attributes;
using Space.Abstraction.Context;
using Space.Abstraction.Contracts;

namespace GlobalPipelines.SharedLib;

// Pipelines below only apply to requests with this interface, so they stay out of unrelated tests
public interface ITraced
{
    List<string> Trace { get; }
}

public record ExactReq(List<string> Trace) : IRequest<string>, ITraced;

public class SharedPipelines
{
    [GlobalPipeline(Order = 10)]
    public ValueTask<TResponse> Generic<TRequest, TResponse>(PipelineContext<TRequest> ctx, PipelineDelegate<TRequest, TResponse> next)
        where TRequest : ITraced
    {
        ctx.Request.Trace.Add("shared");
        return next(ctx);
    }

    [GlobalPipeline(Order = 20)]
    public async Task<string> Exact(PipelineContext<ExactReq> ctx, PipelineDelegate<ExactReq, string> next)
    {
        ctx.Request.Trace.Add("shared exact");
        return await next(ctx);
    }
}
