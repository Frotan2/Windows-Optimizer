namespace SystemGuardian.Core.Recovery;

/// <summary>Resolves a registered <see cref="IOperationExecutor"/> by operation key.</summary>
public interface IOperationExecutorRegistry
{
    /// <summary>Executor for <paramref name="operationKey"/>, or null when none is registered.</summary>
    IOperationExecutor? Resolve(string operationKey);
}

/// <summary>Ordinal-ignore-case map of operation key to executor.</summary>
public sealed class OperationExecutorRegistry : IOperationExecutorRegistry
{
    private readonly Dictionary<string, IOperationExecutor> _byKey;

    public OperationExecutorRegistry(IEnumerable<IOperationExecutor> executors)
    {
        if (executors is null) throw new ArgumentNullException(nameof(executors));
        _byKey = new Dictionary<string, IOperationExecutor>(StringComparer.OrdinalIgnoreCase);
        foreach (var executor in executors)
        {
            if (executor is null) continue;
            _byKey[executor.OperationKey] = executor;
        }
    }

    public IOperationExecutor? Resolve(string operationKey) =>
        operationKey is not null && _byKey.TryGetValue(operationKey, out var executor) ? executor : null;
}
