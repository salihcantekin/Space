using Microsoft.Extensions.DependencyInjection;
using Space.Abstraction;
using Space.Abstraction.Attributes;
using Space.Abstraction.Context;
using Space.Abstraction.Contracts;
using Space.DependencyInjection;

namespace Space.Tests.Handle;

[TestClass]
public class FailureTests
{
    public sealed class Tracker
    {
        public int Disposed { get; set; }
        public List<string> Log { get; } = [];
    }

    public sealed class ScopedResource(Tracker tracker) : IDisposable
    {
        public bool IsDisposed { get; private set; }

        public void Dispose()
        {
            IsDisposed = true;
            tracker.Disposed++;
        }
    }

    public record ThrowingReq : IRequest<string>;
    public record ThrowingPipedReq : IRequest<string>;
    public record FailedTaskReq;
    public record FailedValueTaskReq;
    public record CanceledTaskReq;
    public record PartlyFailing(TaskCompletionSource Gate, bool Synchronous);

    public class FailingHandlers
    {
        // Not async: these throw before returning a task
        [Handle]
        public ValueTask<string> Throwing(HandlerContext<ThrowingReq> ctx) => Fail(ctx.ServiceProvider);

        [Handle]
        public ValueTask<string> ThrowingPiped(HandlerContext<ThrowingPipedReq> ctx) => Fail(ctx.ServiceProvider);

        [Pipeline]
        public ValueTask<string> Pipe(PipelineContext<ThrowingPipedReq> ctx, PipelineDelegate<ThrowingPipedReq, string> next) => next(ctx);

        [Handle]
        public Task FailedTask(HandlerContext<FailedTaskReq> ctx) => Task.FromException(new InvalidOperationException("failed"));

        [Handle]
        public ValueTask FailedValueTask(HandlerContext<FailedValueTaskReq> ctx) => ValueTask.FromException(new InvalidOperationException("failed"));

        [Handle]
        public Task CanceledTask(HandlerContext<CanceledTaskReq> ctx) => Task.FromCanceled(new CancellationToken(true));

        [Notification]
        public ValueTask FirstFails(NotificationContext<PartlyFailing> ctx)
        {
            var error = new InvalidOperationException("first listener");
            return ctx.Request.Synchronous ? throw error : ValueTask.FromException(error);
        }

        [Notification]
        public async ValueTask SecondIsSlow(NotificationContext<PartlyFailing> ctx)
        {
            var tracker = ctx.ServiceProvider.GetRequiredService<Tracker>();
            var resource = ctx.ServiceProvider.GetRequiredService<ScopedResource>();

            await ctx.Request.Gate.Task;
            tracker.Log.Add(resource.IsDisposed ? "disposed" : "alive");
        }

        private static ValueTask<string> Fail(IServiceProvider services)
        {
            services.GetRequiredService<ScopedResource>();
            throw new InvalidOperationException("failed");
        }
    }

    private static ServiceProvider Build(ServiceLifetime lifetime = ServiceLifetime.Scoped)
    {
        var services = new ServiceCollection();
        services.AddSingleton<Tracker>();
        services.AddScoped<ScopedResource>();
        services.AddSpace(opt => opt.ServiceLifetime = lifetime);
        return services.BuildServiceProvider();
    }

    [TestMethod]
    public async Task HandlerThatThrowsSynchronously_DisposesItsScope()
    {
        using var provider = Build();
        var space = provider.GetRequiredService<ISpace>();
        Func<Task>[] sends =
        [
            async () => await space.Send<ThrowingReq, string>(new ThrowingReq()),
            async () => await space.Send<ThrowingPipedReq, string>(new ThrowingPipedReq()),
            async () => await space.Send((IRequest<string>)new ThrowingReq()),
            async () => await space.Send<string>((object)new ThrowingReq()),
        ];

        for (var i = 0; i < sends.Length; i++)
        {
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(sends[i]);
            Assert.AreEqual(i + 1, provider.GetRequiredService<Tracker>().Disposed, $"send {i}");
        }
    }

    [TestMethod]
    [DataRow(ServiceLifetime.Scoped)]
    [DataRow(ServiceLifetime.Singleton)]
    public async Task VoidHandlerWithFailedTask_ReportsTheFailure(ServiceLifetime lifetime)
    {
        using var provider = Build(lifetime);
        var space = provider.GetRequiredService<ISpace>();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await space.Send(new FailedTaskReq()));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await space.Send(new FailedValueTaskReq()));
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(async () => await space.Send(new CanceledTaskReq()));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ParallelPublish_WaitsForEveryListener_WhenOneFails(bool synchronous)
    {
        using var provider = Build();
        var gate = new TaskCompletionSource();

        var publish = Task.Run(async () => await provider.GetRequiredService<ISpace>()
            .Publish(new PartlyFailing(gate, synchronous), NotificationDispatchType.Parallel));

        // Gives a wrong early completion the chance to happen
        await Task.WhenAny(publish, Task.Delay(100));
        Assert.IsFalse(publish.IsCompleted);

        gate.SetResult();
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => publish);

        Assert.AreEqual("first listener", error.Message);
        CollectionAssert.AreEqual(new[] { "alive" }, provider.GetRequiredService<Tracker>().Log);
    }
}
