using Microsoft.Extensions.Caching.Distributed;
using Xunit;

namespace MinimalApi.Extensions.Npgsql.Tests;

using MinimalApi.Extensions.Npgsql.Cache;

public class NpgsqlCacheOptionsTests
{
    [Fact]
    public void Validate_Defaults_ReturnsQuotedQualifiedTable()
    {
        var options = new NpgsqlCacheOptions { ConnectionString = "Host=localhost;Database=db;Username=u;Password=p" };

        Assert.Equal("\"cache\".\"cache_entry\"", options.Validate());
    }

    [Fact]
    public void Validate_CustomNames_UsesCustomQualifiedTable()
    {
        var options = new NpgsqlCacheOptions
        {
            ConnectionString = "Host=localhost",
            SchemaName = "my_cache",
            TableName = "entry_1",
        };

        Assert.Equal("\"my_cache\".\"entry_1\"", options.Validate());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_MissingConnectionString_Throws(string? connectionString)
    {
        var options = new NpgsqlCacheOptions { ConnectionString = connectionString! };

        Assert.Throws<ArgumentException>(() => options.Validate());
    }

    [Theory]
    [InlineData("bad-name")]
    [InlineData("a b")]
    [InlineData("\"quoted\"")]
    [InlineData("1starts_with_digit")]
    [InlineData("drop'; --")]
    public void Validate_InvalidIdentifiers_Throws(string name)
    {
        Assert.Throws<ArgumentException>(() => new NpgsqlCacheOptions { ConnectionString = "Host=localhost", SchemaName = name }.Validate());
        Assert.Throws<ArgumentException>(() => new NpgsqlCacheOptions { ConnectionString = "Host=localhost", TableName = name }.Validate());
    }

    [Fact]
    public void Validate_NonPositiveCleanupInterval_Throws()
    {
        var options = new NpgsqlCacheOptions { ConnectionString = "Host=localhost", CleanupInterval = TimeSpan.Zero };

        Assert.Throws<ArgumentException>(() => options.Validate());
    }

    [Fact]
    public void Validate_NonPositiveCleanupBatchSize_Throws()
    {
        var options = new NpgsqlCacheOptions { ConnectionString = "Host=localhost", CleanupBatchSize = 0 };

        Assert.Throws<ArgumentException>(() => options.Validate());
    }
}
