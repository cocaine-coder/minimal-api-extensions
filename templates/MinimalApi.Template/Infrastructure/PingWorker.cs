namespace MinimalApi.Template.Infrastructure;

// BackgroundService 消费 PingQueue，随应用生命周期启停
public class PingWorker(PingQueue queue, ILogger<PingWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var message in queue.ReadAllAsync(stoppingToken))
            {
                logger.LogInformation("后台作业处理: {Message}", message);
            }
        }
        catch (OperationCanceledException)
        {
            // 正常停机
        }
    }
}
