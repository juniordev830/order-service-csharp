using System.Threading.Channels;
using Microsoft.Extensions.Hosting;

namespace OrderService;

public sealed class OrderQueueUnavailableException : Exception
{
    public OrderQueueUnavailableException() : base("The local command queue is full or stopped.") { }
}

/// <summary>
/// Small, bounded, in-process command queue. A single asynchronous worker executes
/// accepted mutations in admission order. The HTTP caller awaits the actual result.
/// </summary>
public sealed class OrderCommandProcessor : IHostedService
{
    private sealed record Command(Func<OrderWithHistory> Apply, TaskCompletionSource<OrderWithHistory> Result);
    private readonly OrderRepository _repository;
    private readonly Channel<Command> _commands;
    private readonly object _gate = new();
    private Task? _worker;
    private bool _closed;

    public OrderCommandProcessor(OrderRepository repository, int capacity = 64)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (capacity is < 1 or > 1024) throw new ArgumentOutOfRangeException(nameof(capacity));
        _repository = repository;
        _commands = Channel.CreateBounded<Command>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false
        });
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_closed) throw new InvalidOperationException("A stopped processor cannot restart.");
            _worker ??= Task.Run(ConsumeAsync);
        }
        return Task.CompletedTask;
    }


    public Task<OrderWithHistory> CreateAsync(Order order, CancellationToken cancellationToken = default) =>
        EnqueueAsync(() => _repository.AddOrderWithHistory(order), cancellationToken);

    public Task<OrderWithHistory> TransitionAsync(string id, string nextStatus, string expectedStatus,
        CancellationToken cancellationToken = default) =>
        EnqueueAsync(() => _repository.UpdateOrderStatusWithHistory(id, nextStatus, expectedStatus), cancellationToken);

    private async Task<OrderWithHistory> EnqueueAsync(Func<OrderWithHistory> apply, CancellationToken cancellationToken)
    {
        var result = new TaskCompletionSource<OrderWithHistory>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            // Cancellation is checked before admission. After acceptance, the
            // command executes exactly once within this process, even if a client disconnects.
            cancellationToken.ThrowIfCancellationRequested();
            if (_worker is null || _closed || !_commands.Writer.TryWrite(new Command(apply, result)))
                throw new OrderQueueUnavailableException();
        }
        return await result.Task.ConfigureAwait(false);
    }

    private async Task ConsumeAsync()
    {
        await foreach (var command in _commands.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try { command.Result.TrySetResult(command.Apply()); }
            catch (Exception error) { command.Result.TrySetException(error); }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _closed = true;
            _commands.Writer.TryComplete();
            // Reject new submissions and finish accepted commands on graceful stop.
            return (_worker ?? Task.CompletedTask).WaitAsync(cancellationToken);
        }
    }
}
