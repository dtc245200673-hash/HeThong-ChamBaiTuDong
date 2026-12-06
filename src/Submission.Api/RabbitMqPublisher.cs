using System.Text;
using System.Text.Json;
using RabbitMQ.Client;
using Shared.Contracts;

namespace Submission.Api;

public sealed class RabbitMqPublisher : IDisposable
{
    private readonly IConfiguration _config;
    private readonly ILogger<RabbitMqPublisher> _logger;
    private readonly object _lock = new();
    private IConnection? _connection;
    private IModel? _channel;

    public string QueueName => _config["RabbitMQ:SubmissionQueue"] ?? "submission.created";

    public RabbitMqPublisher(IConfiguration config, ILogger<RabbitMqPublisher> logger)
    {
        _config = config;
        _logger = logger;
    }

    private IModel GetOrCreateChannel()
    {
        lock (_lock)
        {
            if (_channel is { IsOpen: true } && _connection is { IsOpen: true })
                return _channel;

            _channel?.Dispose();
            _connection?.Dispose();

            var factory = new ConnectionFactory
            {
                HostName = _config["RabbitMQ:HostName"] ?? "localhost",
                Port = int.TryParse(_config["RabbitMQ:Port"], out var p) ? p : 5672,
                UserName = _config["RabbitMQ:UserName"] ?? "guest",
                Password = _config["RabbitMQ:Password"] ?? "guest",
                AutomaticRecoveryEnabled = true
            };

            _connection = factory.CreateConnection();
            _channel = _connection.CreateModel();
            _channel.QueueDeclare(
                queue: QueueName,
                durable: true,
                exclusive: false,
                autoDelete: false,
                arguments: null);

            return _channel;
        }
    }

    public void PublishSubmissionCreated(SubmissionCreatedEvent evt)
    {
        var channel = GetOrCreateChannel();
        var payload = JsonSerializer.Serialize(evt);
        var body = Encoding.UTF8.GetBytes(payload);

        var props = channel.CreateBasicProperties();
        props.Persistent = true;
        props.ContentType = "application/json";
        props.CorrelationId = evt.CorrelationId.ToString();

        channel.BasicPublish(
            exchange: string.Empty,
            routingKey: QueueName,
            basicProperties: props,
            body: body);

        _logger.LogInformation(
            "[CorrelationId: {CorrelationId}] Published SubmissionCreatedEvent for Submission {SubmissionId} to queue '{Queue}'",
            evt.CorrelationId, evt.SubmissionId, QueueName);
    }

    public void Dispose()
    {
        _channel?.Dispose();
        _connection?.Dispose();
    }
}
