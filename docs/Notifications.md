# Notifications

Space provides a notification system for event-driven communication. Notification handlers are marked with the `[Notification]` attribute and receive events published via the `Publish` method. Notifications can be dispatched in parallel or sequentially.

> Multi-Project Note: If notifications are defined in separate class libraries, ensure exactly one project is configured as root with `<SpaceGenerateRootAggregator>true</SpaceGenerateRootAggregator>` so satellite notification handlers are registered. See `MultiProjectSetup.md`.

## Example
```csharp
public record UserLoggedInSuccessfully(string UserName);

public partial class UserHandlers
{
    [Notification]
    public ValueTask LoginNotificationHandlerForFileLogging(NotificationContext<UserLoggedInSuccessfully> ctx)
    {
        // log details to file
        return ValueTask.CompletedTask;
    }

    [Notification]
    public ValueTask LoginNotificationHandlerForDbLogging(NotificationContext<UserLoggedInSuccessfully> ctx)
    {
        // log details to db
        return ValueTask.CompletedTask;
    }
}

ISpace space = serviceProvider.GetRequiredService<ISpace>();
await space.Publish(new UserLoggedInSuccessfully("sc"));
```

## Which listeners run
`Publish` looks at the runtime type of the event, so it does not matter whether the variable is typed as the event, an interface, a base class or `object`:

```csharp
IDomainEvent evt = new UserLoggedInSuccessfully("sc");
await space.Publish(evt); // runs the UserLoggedInSuccessfully listeners
```

- Listeners of the runtime type run first, then listeners of the type the event was published as (`IDomainEvent` above), if there are any.
- Only these two types are considered. Listeners of other base classes or interfaces of the event do not run.
- With parallel dispatch both groups run concurrently. With sequential dispatch the second group waits for the first.

## Configuration
Set the dispatch type during registration:
```csharp
services.AddSpace(opt =>
{
    opt.NotificationDispatchType = NotificationDispatchType.Parallel; // or Sequential
});
```

## Per-call override
You can override the dispatcher strategy for a single publish call without changing the global configuration:
```csharp
// Force parallel dispatch just for this call
await space.Publish(new UserLoggedInSuccessfully("sc"), NotificationDispatchType.Parallel);

// Or force sequential dispatch for this call
await space.Publish(new UserLoggedInSuccessfully("sc"), NotificationDispatchType.Sequential);
