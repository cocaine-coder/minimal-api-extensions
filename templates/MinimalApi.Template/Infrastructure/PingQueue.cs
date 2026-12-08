using System.Threading.Channels;

namespace MinimalApi.Template.Infrastructure;

// Channel 后台任务骨架：端点入队，PingWorker 消费。
// 生产环境如需可靠投递，请落盘或换外部 broker（此实现进程停止即丢弃未处理消息）
public class PingQueue
{
    private readonly Channel<string> _channel = Channel.CreateBounded<string>(
        new BoundedChannelOptions(1024)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        }
    );

    public ValueTask EnqueueAsync(string message, CancellationToken cancellationToken = default)
    {
        return _channel.Writer.WriteAsync(message, cancellationToken);
    }

    public IAsyncEnumerable<string> ReadAllAsync(CancellationToken cancellationToken = default)
    {
        return _channel.Reader.ReadAllAsync(cancellationToken);
    }
}
