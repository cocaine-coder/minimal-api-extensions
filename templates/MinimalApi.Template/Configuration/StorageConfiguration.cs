using MinimalApi.Extensions.Attributes;

namespace MinimalApi.Template.Configuration;

// SourceGeneration 会自动生成 services.Configure<StorageConfiguration>(configuration.GetSection("Storage"))
[AutoConfigOption("Storage")]
public class StorageConfiguration
{
    public string AppKey { get; set; } = string.Empty;
    public string AppSecret { get; set; } = string.Empty;
}
