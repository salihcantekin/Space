using Microsoft.Extensions.DependencyInjection;
using System.Collections.Generic;

namespace Space.Abstraction;

public partial class SpaceOptions
{
    private readonly List<string> moduleProviderAttributes = [];

    public ServiceLifetime ServiceLifetime { get; set; } = ServiceLifetime.Scoped;

    /// <summary>
    /// Lifetime of <see cref="ISpace"/> itself. With <see cref="ServiceLifetime.Singleton"/> (default) every call to
    /// scoped handlers opens its own scope. With <see cref="ServiceLifetime.Scoped"/> or <see cref="ServiceLifetime.Transient"/>
    /// Send, Publish and nested calls run in the scope that <see cref="ISpace"/> was resolved from.
    /// </summary>
    public ServiceLifetime SpaceLifetime { get; set; } = ServiceLifetime.Singleton;

    public NotificationDispatchType NotificationDispatchType { get; set; } = NotificationDispatchType.Sequential;

}

public enum NotificationDispatchType
{
    Sequential = 0,
    Parallel = 1
}