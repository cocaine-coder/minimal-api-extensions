using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace MinimalApi.Extensions.Npgsql.Tests;

using MinimalApi.Extensions.Npgsql.MessageQueue;

public class NpgsqlMessageQueueOptionsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_MissingConnectionString_Throws(string? connectionString)
    {
        var options = new NpgsqlMessageQueueOptions { ConnectionString = connectionString! };

        Assert.Throws<ArgumentException>(() => options.Validate());
    }

    [Theory]
    [InlineData("bad-name")]
    [InlineData("a b")]
    [InlineData("1digit")]
    [InlineData("'; --")]
    public void Validate_InvalidSchemaName_Throws(string schema)
    {
        Assert.Throws<ArgumentException>(() =>
            new NpgsqlMessageQueueOptions { ConnectionString = "Host=localhost", SchemaName = schema }.Validate());
    }

    [Fact]
    public void Validate_Defaults_Succeeds()
    {
        Assert.Equal("\"mq\"", new NpgsqlMessageQueueOptions { ConnectionString = "Host=localhost" }.Validate());
    }

    [Theory]
    [InlineData(nameof(NpgsqlMessageQueueOptions.DefaultVisibilityTimeout))]
    [InlineData(nameof(NpgsqlMessageQueueOptions.EventRetention))]
    [InlineData(nameof(NpgsqlMessageQueueOptions.CleanupInterval))]
    [InlineData(nameof(NpgsqlMessageQueueOptions.SubscribePollInterval))]
    public void Validate_NonPositiveTimeSpans_Throw(string property)
    {
        var options = new NpgsqlMessageQueueOptions { ConnectionString = "Host=localhost" };
        typeof(NpgsqlMessageQueueOptions).GetProperty(property)!.SetValue(options, TimeSpan.Zero);

        Assert.Throws<ArgumentException>(() => options.Validate());
    }
}

public class JsonMessageSerializerTests
{
    private record Sample(int Count, string Name);

    [Fact]
    public void RoundTrips_PreservesValues()
    {
        var serializer = new JsonMessageSerializer(null);
        var payload = serializer.Serialize(new Sample(3, "咪呢猫"));

        Assert.Equal(new Sample(3, "咪呢猫"), serializer.Deserialize<Sample>(payload));
    }

    [Fact]
    public void Deserialize_MalformedPayload_Throws()
    {
        Assert.ThrowsAny<Exception>(() => new JsonMessageSerializer(null).Deserialize<Sample>("not json"u8.ToArray()));
    }
}

public class DependencyInjectionTests
{
    [Fact]
    public void AddNpgsqlMessageQueue_RegistersBothAbstractionsAndCleanup()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNpgsqlMessageQueue("Host=localhost;Database=mq;Username=u;Password=p");

        Assert.IsType<NpgsqlWorkQueue>(services.BuildServiceProvider().GetRequiredService<IWorkQueue>());
        Assert.IsType<NpgsqlEventBus>(services.BuildServiceProvider().GetRequiredService<IEventBus>());

        Assert.Single(services, d => d.ServiceType == typeof(IHostedService));
    }

    [Fact]
    public void AddNpgsqlMessageQueue_CalledTwice_DoesNotDuplicateCleanup()
    {
        var services = new ServiceCollection();
        var cs = "Host=localhost;Database=mq;Username=u;Password=p";
        services.AddNpgsqlMessageQueue(cs);
        services.AddNpgsqlMessageQueue(cs);

        Assert.Single(services, d => d.ServiceType == typeof(IHostedService));
    }

    [Fact]
    public void AddNpgsqlMessageQueue_OptionsComposeWithExternalConfigure()
    {
        var services = new ServiceCollection();
        services.AddOptions();
        services.Configure<NpgsqlMessageQueueOptions>(o => o.DefaultMaxAttempts = 9);
        services.AddNpgsqlMessageQueue("Host=localhost");

        var resolved = services.BuildServiceProvider().GetRequiredService<IOptions<NpgsqlMessageQueueOptions>>().Value;

        Assert.Equal(9, resolved.DefaultMaxAttempts);
        Assert.Equal("Host=localhost", resolved.ConnectionString);
    }

    [Fact]
    public void AddNpgsqlMessageQueue_InvalidSchema_ThrowsOnFirstResolve()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNpgsqlMessageQueue("Host=localhost", o => o.SchemaName = "bad-name");

        Assert.Throws<ArgumentException>(() => services.BuildServiceProvider().GetRequiredService<IWorkQueue>());
    }
}
