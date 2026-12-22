namespace Space.Abstraction.Registry;

/// <summary>
/// Global pipelines of one assembly. Implemented by generated code and called once for every registered handler.
/// </summary>
public interface IGlobalPipelineSource
{
    void Collect<TRequest, TResponse>(GlobalPipelineCollector<TRequest, TResponse> pipelines);
}
