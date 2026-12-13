using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Shared.Contracts;

namespace Grading.Worker;

public sealed class Worker(
    IServiceScopeFactory scopeFactory,
    IConfiguration config,
    ILogger<Worker> logger) : BackgroundService
{
    private IConnection? _connection;
    private IModel? _channel;

    private string SubmissionQueue => config["RabbitMQ:SubmissionQueue"] ?? "submission.created";
    private string GradedQueue => config["RabbitMQ:GradedQueue"] ?? "submission.graded";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                ConnectAndConsume();
                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning("RabbitMQ connection error in Grading.Worker: {Message}. Retrying in 3s...", ex.Message);
                CleanupRabbitMq();
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }
    }

    private void ConnectAndConsume()
    {
        var factory = new ConnectionFactory
        {
            HostName = config["RabbitMQ:HostName"] ?? "localhost",
            Port = int.TryParse(config["RabbitMQ:Port"], out var p) ? p : 5672,
            UserName = config["RabbitMQ:UserName"] ?? "guest",
            Password = config["RabbitMQ:Password"] ?? "guest",
            DispatchConsumersAsync = true,
            AutomaticRecoveryEnabled = true
        };

        _connection = factory.CreateConnection();
        _channel = _connection.CreateModel();

        _channel.QueueDeclare(queue: SubmissionQueue, durable: true, exclusive: false, autoDelete: false, arguments: null);
        _channel.QueueDeclare(queue: GradedQueue, durable: true, exclusive: false, autoDelete: false, arguments: null);
        _channel.BasicQos(prefetchSize: 0, prefetchCount: 1, global: false);

        var consumer = new AsyncEventingBasicConsumer(_channel);
        consumer.Received += async (_, ea) =>
        {
            try
            {
                var json = Encoding.UTF8.GetString(ea.Body.ToArray());
                var evt = JsonSerializer.Deserialize<SubmissionCreatedEvent>(json);

                if (evt is null)
                {
                    logger.LogWarning("Received invalid message payload. Acknowledging to discard.");
                    _channel.BasicAck(ea.DeliveryTag, multiple: false);
                    return;
                }

                await ProcessSubmissionAsync(evt);
                _channel.BasicAck(ea.DeliveryTag, multiple: false);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error processing submission message. Requeuing...");
                await Task.Delay(1000);
                _channel.BasicNack(ea.DeliveryTag, multiple: false, requeue: true);
            }
        };

        _channel.BasicConsume(queue: SubmissionQueue, autoAck: false, consumer: consumer);
        logger.LogInformation("Grading.Worker connected and listening on queue '{Queue}'.", SubmissionQueue);
    }

    private async Task ProcessSubmissionAsync(SubmissionCreatedEvent evt)
    {
        logger.LogInformation(
            "[CorrelationId: {CorrelationId}] Start grading Submission {SubmissionId} (Student: {StudentId})",
            evt.CorrelationId, evt.SubmissionId, evt.StudentId);

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GradingDbContext>();

        var submission = await db.Submissions.FirstOrDefaultAsync(s => s.Id == evt.SubmissionId);
        if (submission is null)
        {
            logger.LogWarning(
                "[CorrelationId: {CorrelationId}] Submission {SubmissionId} not found in DB.",
                evt.CorrelationId, evt.SubmissionId);
            return;
        }

        // Idempotent check: bỏ qua nếu bài đã được chấm trước đó
        if (submission.Status == "Graded")
        {
            logger.LogInformation(
                "[CorrelationId: {CorrelationId}] Submission {SubmissionId} already graded. Skipping duplicate message.",
                evt.CorrelationId, evt.SubmissionId);
            return;
        }

        // Giả lập thời gian chấm bài tự động (3 giây)
        await Task.Delay(TimeSpan.FromSeconds(3));

        var (score, feedback) = EvaluateSubmission(evt.Content);
        var gradedAt = DateTime.UtcNow;

        submission.Score = score;
        submission.Feedback = feedback;
        submission.Status = "Graded";
        submission.GradedAtUtc = gradedAt;

        await db.SaveChangesAsync();

        var gradedEvent = new SubmissionGradedEvent(
            submission.Id,
            submission.AssignmentId,
            submission.StudentId,
            score,
            feedback,
            submission.Status,
            gradedAt,
            evt.CorrelationId);

        PublishGradedEvent(gradedEvent);

        logger.LogInformation(
            "[CorrelationId: {CorrelationId}] Finished grading Submission {SubmissionId}: Score={Score}/10",
            evt.CorrelationId, evt.SubmissionId, score);
    }

    private static (decimal Score, string Feedback) EvaluateSubmission(string content)
    {
        var trimmed = content.Trim();
        var length = trimmed.Length;

        if (length < 15)
            return (3.0m, "Bài làm quá ngắn, thiếu nội dung triển khai chi tiết.");

        string[] keywords = ["api", "http", "async", "await", "rabbitmq", "queue", "json", "socket", "class", "public", "return"];
        var matchedCount = keywords.Count(k => trimmed.Contains(k, StringComparison.OrdinalIgnoreCase));

        var baseScore = length >= 80 ? 7.0m : 5.5m;
        var bonus = Math.Min(3.0m, matchedCount * 0.75m);
        var finalScore = Math.Min(10.0m, Math.Round(baseScore + bonus, 1));

        var feedback = finalScore >= 8.5m
            ? $"Bài làm tốt, trình bày rõ ràng và áp dụng đúng từ khóa kỹ thuật ({matchedCount} tiêu chí đạt)."
            : $"Bài làm đạt yêu cầu cơ bản ({matchedCount} tiêu chí kỹ thuật). Cần bổ sung thêm chi tiết xử lý.";

        return (finalScore, feedback);
    }

    private void PublishGradedEvent(SubmissionGradedEvent evt)
    {
        if (_channel is null) return;

        var payload = JsonSerializer.Serialize(evt);
        var body = Encoding.UTF8.GetBytes(payload);

        var props = _channel.CreateBasicProperties();
        props.Persistent = true;
        props.ContentType = "application/json";
        props.CorrelationId = evt.CorrelationId.ToString();

        _channel.BasicPublish(
            exchange: string.Empty,
            routingKey: GradedQueue,
            basicProperties: props,
            body: body);
    }

    private void CleanupRabbitMq()
    {
        try { _channel?.Dispose(); } catch { }
        try { _connection?.Dispose(); } catch { }
        _channel = null;
        _connection = null;
    }

    public override void Dispose()
    {
        CleanupRabbitMq();
        base.Dispose();
    }
}