namespace Dealio.Tests.Integration;

using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Dealio.Application.Ai;
using Dealio.Application.Interfaces.Services;
using Dealio.Infrastructure.Ai;
using Dealio.Infrastructure.Persistence;
using RabbitMQ.Client;

// The recovery sweep only ticks after 12 seconds, so every assertion here has
// to resolve well before that: a row appearing in the window proves the
// RabbitMQ consumer did the work, not the sweep.
public sealed class ProductEnrichmentConsumerTests : TestBase
{
    private const string RabbitUser = "dealio_test";
    private const string RabbitPassword = "dealio_test_password";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public ProductEnrichmentConsumerTests() : base(enableRabbitMq: true) { }

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        services.RemoveAll<IEmbeddingService>();
        services.AddSingleton<IEmbeddingService>(new FakeEmbeddingService());

        // The worker exits at startup when no key is configured. The key is a
        // dummy: the fake provider is what actually answers the calls.
        services.PostConfigure<EmbeddingOptions>(options => options.ApiKey = "test-only-embedding-key");
    }

    [Fact]
    public async Task EmbeddingJob_IsConsumedAndStoredBeforeTheSweepRuns()
    {
        var productId = await SeedProductAsync();

        await PublishAsync(EnrichmentRouting.EmbeddingMessageType, productId);

        await EventuallyAsync(async () =>
        {
            using var scope = CreateServiceScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            return await db.ProductEmbeddings.AnyAsync(e =>
                e.ProductId == productId && e.Model == FakeEmbeddingService.ModelName);
        }, TimeSpan.FromSeconds(8));
    }

    [Fact]
    public async Task AttributeJob_IsConsumedAndStoredBeforeTheSweepRuns()
    {
        var productId = await SeedProductAsync();

        await PublishAsync(EnrichmentRouting.AttributesMessageType, productId);

        await EventuallyAsync(async () =>
        {
            using var scope = CreateServiceScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            return await db.ProductAttributes.AnyAsync(a =>
                a.ProductId == productId && a.Source == "heuristic");
        }, TimeSpan.FromSeconds(8));
    }

    private async Task PublishAsync(string messageType, Guid productId)
    {
        var factory = new ConnectionFactory
        {
            HostName = "localhost",
            Port = GetRabbitMqPort(),
            UserName = RabbitUser,
            Password = RabbitPassword,
        };

        await using var connection = await factory.CreateConnectionAsync();
        var queue = messageType == EnrichmentRouting.EmbeddingMessageType
            ? EnrichmentRouting.EmbeddingQueue
            : EnrichmentRouting.AttributesQueue;

        // Publishing before the worker has declared the queue and bound it to
        // the topic exchange would silently drop the message.
        await WaitForConsumerAsync(connection, queue);

        await using var channel = await connection.CreateChannelAsync();
        await channel.ExchangeDeclareAsync(
            EnrichmentRouting.WorkExchange, ExchangeType.Topic, durable: true);

        var payload = new EnrichmentJobPayload(1, Guid.NewGuid(), productId, DateTime.UtcNow);
        var properties = new BasicProperties
        {
            DeliveryMode = DeliveryModes.Persistent,
            ContentType = "application/json",
            MessageId = payload.MessageId.ToString(),
        };
        await channel.BasicPublishAsync(
            EnrichmentRouting.WorkExchange,
            messageType,
            mandatory: true,
            basicProperties: properties,
            body: JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions));
    }

    private static async Task WaitForConsumerAsync(IConnection connection, string queue)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            await using var probe = await connection.CreateChannelAsync();
            try
            {
                var status = await probe.QueueDeclarePassiveAsync(queue);
                if (status.ConsumerCount >= 1) return;
            }
            catch (Exception)
            {
                // The queue does not exist yet; the worker is still starting.
            }
            await Task.Delay(250);
        }
        throw new TimeoutException($"No enrichment consumer appeared on {queue}.");
    }

    private int GetRabbitMqPort()
    {
        using var scope = CreateServiceScope();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        return configuration.GetValue<int>("RabbitMq:Port");
    }

    private static async Task EventuallyAsync(Func<Task<bool>> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return;
            await Task.Delay(150);
        }
        throw new TimeoutException("The enrichment consumer did not persist the job result.");
    }
}
