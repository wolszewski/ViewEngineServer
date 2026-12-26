using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using LiveViewEngine.Core.DataIngest;
using LiveViewEngine.Core.Views;
using Microsoft.Extensions.Logging.Abstractions;
using ViewEngineServer.WebApp.WebSocket;

namespace LiveViewEngine.Core.Benchmarks;

// Per-mutation cost with the real WebSocketOutboundPublisher: propagation, frame encoding, queueing and
// flushing, all on the collection worker. The engine drives the publisher, so these keep compiling when the
// publisher's internals change. Every result is per mutation.

// AR-13: many subscribers on one view.
[MemoryDiagnoser]
[HideColumns("Error", "StdDev", "RatioSD")]
public class OutboundFanOutBenchmarks
{
    private OutboundHarness _harness = null!;

    [Params(1, 100, 1000)]
    public int Subscribers;

    [GlobalSetup(Target = nameof(UpdateRow))]
    public void SetupUpdate() => _harness = OutboundHarness.ForUpdates(Subscribers, OutboundMessageFormat.Compact);

    [GlobalSetup(Target = nameof(UpdateRow_Json))]
    public void SetupUpdateJson() => _harness = OutboundHarness.ForUpdates(Subscribers, OutboundMessageFormat.Json);

    [GlobalSetup(Target = nameof(ReplaceRow))]
    public void SetupReplace() => _harness = OutboundHarness.ForReplaces(Subscribers, OutboundMessageFormat.Compact);

    [GlobalCleanup]
    public void Cleanup() => _harness.Dispose();

    // Three changed fields: a small frame.
    [Benchmark(OperationsPerInvoke = OutboundHarness.BatchSize)]
    public Task UpdateRow() => _harness.IngestBatchAsync();

    [Benchmark(OperationsPerInvoke = OutboundHarness.BatchSize)]
    public Task UpdateRow_Json() => _harness.IngestBatchAsync();

    // A sort change moves a row into or out of a full viewport: a frame with a whole 20-field row.
    [Benchmark(OperationsPerInvoke = OutboundHarness.BatchSize)]
    public Task ReplaceRow() => _harness.IngestBatchAsync();
}

// AR-11: one active subscription, while idle connections watch a collection that never changes.
[MemoryDiagnoser]
[HideColumns("Error", "StdDev", "RatioSD")]
public class OutboundIdleConnectionsBenchmarks
{
    private OutboundHarness _harness = null!;

    [Params(0, 1000)]
    public int IdleConnections;

    [GlobalSetup]
    public void Setup()
    {
        _harness = OutboundHarness.ForUpdates(subscribers: 1, OutboundMessageFormat.Compact);
        _harness.AddIdleConnections(IdleConnections);
    }

    [GlobalCleanup]
    public void Cleanup() => _harness.Dispose();

    [Benchmark(OperationsPerInvoke = OutboundHarness.BatchSize)]
    public Task UpdateRow() => _harness.IngestBatchAsync();
}

internal sealed class OutboundHarness : IDisposable
{
    public const int BatchSize = 100;
    private const int RowCount = 10_000;
    private const int PageSize = 50;
    private const string CollectionId = "objects";
    private const string IdleCollectionId = "idle";

    private readonly WebSocketOutboundPublisher _publisher =
        new(NullLogger<WebSocketOutboundPublisher>.Instance, new WebSocketOutboundOptions());
    private readonly List<SinkWebSocket> _sockets = [];
    private readonly Task<IngestResult>[] _pending = new Task<IngestResult>[BatchSize];
    private readonly UpsertRowCommand[][] _batches;
    private readonly ViewEngine _engine;
    private int _nextBatch;

    private OutboundHarness(int subscribers, OutboundMessageFormat format, ViewDefinition view, UpsertRowCommand[][] batches)
    {
        _batches = batches;
        _engine = ViewEngineBenchmarks.CreateEngine([.. Enumerable.Repeat(view, subscribers)], _publisher);
        foreach (var insert in ViewEngineBenchmarks.BuildInsertCommands(RowCount))
        {
            Check(_engine.IngestAsync(insert).GetAwaiter().GetResult());
        }

        // CreateEngine subscribes view i as connection i + 1. Connecting only now keeps the seeding out of the queues.
        for (int i = 0; i < subscribers; i++)
        {
            Connect(i + 1, format);
        }

        VerifyDelivery();
    }

    public static OutboundHarness ForUpdates(int subscribers, OutboundMessageFormat format)
    {
        // Arrival order keeps the first PageSize rows in every viewport. Two batches with different values, so each
        // mutation changes something.
        var batches = new[] { "a", "b" }.Select(value => Enumerable.Range(0, BatchSize).Select(i => Upsert(
            i % PageSize,
            ("f04", $"{value}{i}.25"),
            ("f09", $"PORT-{value}{i}"),
            ("f15", $"note-{value}{i}"))).ToArray()).ToArray();
        return new OutboundHarness(subscribers, format, new ViewDefinition { CollectionId = CollectionId }, batches);
    }

    public static OutboundHarness ForReplaces(int subscribers, OutboundMessageFormat format)
    {
        // Row i is seeded with day i % 28 + 1 of month i % 12 + 1, so rows with i % 12 == 0 sort last here. Each one
        // jumps to the top and then back, which leaves the data as it was after every batch.
        var view = new ViewDefinition { CollectionId = CollectionId, SortColumn = "date", SortAscending = false };
        var batch = Enumerable.Range(0, BatchSize / 2).SelectMany(i => new[]
        {
            Upsert(i * 12, ("date", "2025-01-01")),
            Upsert(i * 12, ("date", $"2024-01-{(i * 12 % 28) + 1:D2}"))
        }).ToArray();
        return new OutboundHarness(subscribers, format, view, [batch]);
    }

    public void AddIdleConnections(int count)
    {
        Check(_engine.IngestAsync(new CreateCollectionCommand
        {
            CollectionId = IdleCollectionId,
            Schema = new(IdleCollectionId, ["value"])
        }).GetAwaiter().GetResult());

        var firstId = _sockets.Count + 1;
        for (int id = firstId; id < firstId + count; id++)
        {
            _engine.SubscribeAsync(new SubscribeCommand
            {
                ConnectionId = id,
                View = new ViewDefinition { CollectionId = IdleCollectionId },
                PageSize = PageSize
            }).GetAwaiter().GetResult();
            Connect(id, OutboundMessageFormat.Compact);
        }
    }

    // Queues the whole batch before awaiting it, so the worker runs without a thread hop between mutations.
    public async Task IngestBatchAsync()
    {
        var batch = _batches[_nextBatch];
        _nextBatch = (_nextBatch + 1) % _batches.Length;
        for (int i = 0; i < batch.Length; i++)
        {
            _pending[i] = _engine.IngestAsync(batch[i]);
        }

        foreach (var pending in _pending)
        {
            Check(await pending.ConfigureAwait(false));
        }
    }

    public void Dispose()
    {
        _engine.Dispose();
        Task.WaitAll(Enumerable.Range(1, _sockets.Count).Select(_publisher.UnregisterAsync).ToArray());
    }

    private void Connect(int connectionId, OutboundMessageFormat format)
    {
        var socket = new SinkWebSocket();
        _sockets.Add(socket);
        _publisher.Register(connectionId, socket);
        _publisher.ConfigureSubscription(connectionId, subscriptionId: 0, format, snapshotActive: false);
    }

    // Guards against measuring mutations that never reach a client.
    private void VerifyDelivery()
    {
        IngestBatchAsync().GetAwaiter().GetResult();
        if (!SpinWait.SpinUntil(() => _sockets.All(socket => socket.FramesSent > 0), TimeSpan.FromSeconds(10)))
        {
            throw new InvalidOperationException("A subscriber received no frames, so the benchmark would measure nothing.");
        }
    }

    private static void Check(IngestResult result)
    {
        if (!result.Success)
        {
            throw new InvalidOperationException(result.Error);
        }
    }

    private static UpsertRowCommand Upsert(int row, params (string Name, string? Value)[] fields) => new()
    {
        CollectionId = CollectionId,
        Key = $"O{row + 1:D5}",
        Fields = fields.ToDictionary(field => field.Name, field => field.Value)
    };
}

// A client that accepts every frame at once, so queues stay short and no network time is measured.
internal sealed class SinkWebSocket : WebSocket
{
    private long _framesSent;
    private volatile WebSocketState _state = WebSocketState.Open;

    public long FramesSent => Volatile.Read(ref _framesSent);
    public override WebSocketCloseStatus? CloseStatus => null;
    public override string? CloseStatusDescription => null;
    public override string? SubProtocol => null;
    public override WebSocketState State => _state;

    public override Task SendAsync(
        ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
    {
        Volatile.Write(ref _framesSent, _framesSent + 1);
        return Task.CompletedTask;
    }

    public override ValueTask SendAsync(
        ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
    {
        Volatile.Write(ref _framesSent, _framesSent + 1);
        return ValueTask.CompletedTask;
    }

    public override void Abort() => _state = WebSocketState.Aborted;

    public override Task CloseAsync(
        WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;

    public override Task CloseOutputAsync(
        WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;

    public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public override void Dispose()
    {
    }
}
