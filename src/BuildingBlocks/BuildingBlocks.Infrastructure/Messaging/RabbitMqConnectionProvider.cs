using BuildingBlocks.Contracts.Messaging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace BuildingBlocks.Infrastructure.Messaging;

public sealed class RabbitMqSettings
{
    public const string SectionName = "RabbitMq";
    public string HostName { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string UserName { get; set; } = "guest";
    public string Password { get; set; } = "guest";
    public string VirtualHost { get; set; } = "/";
    public int ConsumerMaxRetryAttempts { get; set; } = RabbitMqConstants.ConsumerMaxRetryAttempts;
    public int ConsumerBaseRetryDelayMs { get; set; } = RabbitMqConstants.ConsumerBaseRetryDelayMs;
    public int ConsumerMaxRetryDelayMs { get; set; } = RabbitMqConstants.ConsumerMaxRetryDelayMs;
}

public interface IRabbitMqConnectionProvider : IAsyncDisposable
{
    Task<IConnection> GetConnectionAsync(CancellationToken cancellationToken = default);
}

public sealed class RabbitMqConnectionProvider(IOptions<RabbitMqSettings> options) : IRabbitMqConnectionProvider
{
    private readonly RabbitMqSettings _settings = options.Value;
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private IConnection? _connection;

    public async Task<IConnection> GetConnectionAsync(CancellationToken cancellationToken = default)
    {
        if (_connection is { IsOpen: true })
            return _connection;

        await _semaphore.WaitAsync(cancellationToken);
        try
        {
            if (_connection is { IsOpen: true })
                return _connection;

            var factory = new ConnectionFactory
            {
                HostName = _settings.HostName,
                Port = _settings.Port,
                UserName = _settings.UserName,
                Password = _settings.Password,
                VirtualHost = _settings.VirtualHost,
                AutomaticRecoveryEnabled = true
            };

            _connection = await factory.CreateConnectionAsync(cancellationToken);
            return _connection;
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }
        _semaphore.Dispose();
    }
}
