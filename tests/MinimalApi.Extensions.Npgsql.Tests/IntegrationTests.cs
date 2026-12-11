using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace MinimalApi.Extensions.Npgsql.Tests;

using MinimalApi.Extensions.Npgsql.MessageQueue;

/// <summary>
/// End-to-end tests against a real PostgreSQL instance.
/// Connection string comes from MINIMALAPI_NPGSQL_ITEST_CS. Skips (not fails) when the database is unreachable.
/// All tests share one isolated schema (mq_itest) which is dropped after the run.
/// </summary>
public sealed class MqFixture : IAsyncLifetime
{
    public const string Schema = "mq_itest";

    public string ConnectionString { get; } =
        Environment.GetEnvironmentVariable("MINIMALAPI_NPGSQL_ITEST_CS")
        ?? "Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=postgres";

    public bool Available { get; private set; }

    public NpgsqlMessageQueueOptions CreateOptions() => new()
    {
        ConnectionString = ConnectionString,
        SchemaName = Schema,
        SubscribePollInterval = TimeSpan.FromSeconds(1),
    };

    public async ValueTask InitializeAsync()
    {
        try
        {
            await using var conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(ConnectionString) { Timeout = 3 }.ConnectionString);
            await conn.OpenAsync();
            Available = true;
        }
        catch
        {
            Available = false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!Available) return;
        await using var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"DROP SCHEMA IF EXISTS \"{Schema}\" CASCADE", conn);
        await cmd.ExecuteNonQueryAsync();
    }
}

[CollectionDefinition("mq")]
public class MqCollection : ICollectionFixture<MqFixture>;

[Collection("mq")]
public class WorkQueueIntegrationTests(MqFixture fixture)
{
    private readonly string _queue = "q_" + Guid.NewGuid().ToString("N")[..12];

    private NpgsqlWorkQueue CreateQueue(Action<NpgsqlMessageQueueOptions>? configure = null)
    {
        var options = fixture.CreateOptions();
        configure?.Invoke(options);
        return new NpgsqlWorkQueue(Options.Create(options));
    }

    private async Task SkipUnlessDbAsync()
    {
        if (!fixture.Available)
            Assert.Skip("PostgreSQL not reachable; set MINIMALAPI_NPGSQL_ITEST_CS to run integration tests.");
        await Task.CompletedTask;
    }

    private async Task<short> GetStatusAsync(NpgsqlWorkQueue _, long id)
    {
        await using var conn = new NpgsqlConnection(fixture.ConnectionString);
        await conn.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd = new NpgsqlCommand($"SELECT status FROM \"{MqFixture.Schema}\".message WHERE id = $1", conn);
        cmd.Parameters.AddWithValue(id);
        return (short)Convert.ChangeType((await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken))!, typeof(short));
    }

    private record Job(string Name, int Count);

    [Fact]
    public async Task Enqueue_Receive_Complete_RoundTrips()
    {
        await SkipUnlessDbAsync();
        var queue = CreateQueue();

        var id = await queue.EnqueueAsync(_queue, new Job("咪呢猫", 7), cancellationToken: TestContext.Current.CancellationToken);
        var items = await queue.ReceiveAsync<Job>(_queue, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Single(items);
        Assert.Equal(id, items[0].Id);
        Assert.Equal(new Job("咪呢猫", 7), items[0].Message);
        Assert.Equal(1, items[0].Attempts);

        await queue.CompleteAsync(id, TestContext.Current.CancellationToken);
        Assert.Empty(await queue.ReceiveAsync<Job>(_queue, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Received_Message_Is_Hidden_Until_Visibility_Expires_Then_Redelivered()
    {
        await SkipUnlessDbAsync();
        var queue = CreateQueue(o => o.DefaultVisibilityTimeout = TimeSpan.FromSeconds(1));
        await queue.EnqueueAsync(_queue, new Job("x", 1), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Single(await queue.ReceiveAsync<Job>(_queue, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Empty(await queue.ReceiveAsync<Job>(_queue, cancellationToken: TestContext.Current.CancellationToken));

        await Task.Delay(1300, TestContext.Current.CancellationToken);
        var redelivered = await queue.ReceiveAsync<Job>(_queue, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Single(redelivered);
        Assert.Equal(2, redelivered[0].Attempts);
    }

    [Fact]
    public async Task Exhausted_Attempts_Become_DeadLetters_And_Are_Never_Delivered()
    {
        await SkipUnlessDbAsync();
        var queue = CreateQueue(o => o.DefaultVisibilityTimeout = TimeSpan.FromSeconds(0.5));

        var id = await queue.EnqueueAsync(_queue, new Job("poison", 1), maxAttempts: 2, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Single(await queue.ReceiveAsync<Job>(_queue, cancellationToken: TestContext.Current.CancellationToken)); // attempt 1
        await Task.Delay(700, TestContext.Current.CancellationToken);
        Assert.Single(await queue.ReceiveAsync<Job>(_queue, cancellationToken: TestContext.Current.CancellationToken)); // attempt 2
        await Task.Delay(700, TestContext.Current.CancellationToken);
        Assert.Empty(await queue.ReceiveAsync<Job>(_queue, cancellationToken: TestContext.Current.CancellationToken)); // dead

        Assert.Equal(3, (int)await GetStatusAsync(queue, id));
    }

    [Fact]
    public async Task Concurrent_Consumers_Never_See_The_Same_Message()
    {
        await SkipUnlessDbAsync();
        var queue = CreateQueue();
        for (var i = 0; i < 20; i++)
        {
            await queue.EnqueueAsync(_queue, new Job("j" + i, i), cancellationToken: TestContext.Current.CancellationToken);
        }

        var a = queue.ReceiveAsync<Job>(_queue, 20, TestContext.Current.CancellationToken);
        var b = queue.ReceiveAsync<Job>(_queue, 20, TestContext.Current.CancellationToken);
        await Task.WhenAll(a, b);

        var ids = a.Result.Select(x => x.Id).Concat(b.Result.Select(x => x.Id)).ToList();
        Assert.Equal(20, ids.Count);
        Assert.Equal(20, ids.Distinct().Count());
    }

    [Fact]
    public async Task Delayed_Message_Is_Invisible_Until_Delay_Elapses()
    {
        await SkipUnlessDbAsync();
        var queue = CreateQueue();
        await queue.EnqueueAsync(_queue, new Job("later", 1), delay: TimeSpan.FromSeconds(1), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Empty(await queue.ReceiveAsync<Job>(_queue, cancellationToken: TestContext.Current.CancellationToken));

        await Task.Delay(1300, TestContext.Current.CancellationToken);
        Assert.Single(await queue.ReceiveAsync<Job>(_queue, cancellationToken: TestContext.Current.CancellationToken));
    }
}

[Collection("mq")]
public class EventBusIntegrationTests(MqFixture fixture)
{
    private readonly string _topic = "t_" + Guid.NewGuid().ToString("N")[..12];

    private NpgsqlEventBus CreateBus() => new(Options.Create(fixture.CreateOptions()));

    private async Task SkipUnlessDbAsync()
    {
        if (!fixture.Available)
            Assert.Skip("PostgreSQL not reachable; set MINIMALAPI_NPGSQL_ITEST_CS to run integration tests.");
        await Task.CompletedTask;
    }

    private record Tick(string Tag);

    [Fact]
    public async Task Publish_Reaches_All_Subscribers()
    {
        await SkipUnlessDbAsync();
        var bus = CreateBus();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var a = new TaskCompletionSource<Tick>(TaskCreationOptions.RunContinuationsAsynchronously);
        var b = new TaskCompletionSource<Tick>(TaskCreationOptions.RunContinuationsAsynchronously);

        var subA = bus.SubscribeAsync<Tick>(_topic, "sub-a", (t, ct) => { a.TrySetResult(t); return Task.CompletedTask; }, cts.Token);
        var subB = bus.SubscribeAsync<Tick>(_topic, "sub-b", (t, ct) => { b.TrySetResult(t); return Task.CompletedTask; }, cts.Token);

        await Task.Delay(500, TestContext.Current.CancellationToken); // let cursors initialize
        await bus.PublishAsync(_topic, new Tick("hello"), TestContext.Current.CancellationToken);

        Assert.Equal(new Tick("hello"), await a.Task);
        Assert.Equal(new Tick("hello"), await b.Task);

        cts.Cancel();
        await Task.WhenAll(subA, subB);
    }

    [Fact]
    public async Task New_Subscriber_Starts_At_Now_Not_From_History()
    {
        await SkipUnlessDbAsync();
        var bus = CreateBus();
        await bus.PublishAsync(_topic, new Tick("before"), TestContext.Current.CancellationToken);

        var got = new TaskCompletionSource<Tick>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var sub = bus.SubscribeAsync<Tick>(_topic, "late", (t, _) => { got.TrySetResult(t); return Task.CompletedTask; }, cts.Token);

        await Assert.ThrowsAnyAsync<TimeoutException>(() => got.Task.WaitAsync(TimeSpan.FromSeconds(3)));

        await bus.PublishAsync(_topic, new Tick("after"), TestContext.Current.CancellationToken);
        Assert.Equal(new Tick("after"), await got.Task.WaitAsync(TimeSpan.FromSeconds(10)));

        cts.Cancel();
        await sub;
    }

    [Fact]
    public async Task Cursor_Survives_Restart_And_Catches_Up()
    {
        await SkipUnlessDbAsync();
        var bus = CreateBus();
        var received = new List<string>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var sub = bus.SubscribeAsync<Tick>(_topic, "durable", (t, _) => { lock (received) { received.Add(t.Tag); } return Task.CompletedTask; }, cts.Token);

        await Task.Delay(500, TestContext.Current.CancellationToken);
        await bus.PublishAsync(_topic, new Tick("one"), TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => received.Count == 1);

        cts.Cancel(); // subscriber goes offline mid-topic
        await sub;

        await bus.PublishAsync(_topic, new Tick("two"), TestContext.Current.CancellationToken);
        await bus.PublishAsync(_topic, new Tick("three"), TestContext.Current.CancellationToken);

        using var cts2 = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var sub2 = bus.SubscribeAsync<Tick>(_topic, "durable", (t, _) => { lock (received) { received.Add(t.Tag); } return Task.CompletedTask; }, cts2.Token);

        await WaitUntilAsync(() => received.Count == 3);
        lock (received) { Assert.Equal(["one", "two", "three"], received); }

        cts2.Cancel();
        await sub2;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.Fail("Timed out waiting for condition.");
    }
}
