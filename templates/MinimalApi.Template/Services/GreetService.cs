using MinimalApi.Extensions.Attributes;
using MinimalApi.Template.Services.Abstractions;

namespace MinimalApi.Template.Services;

// SourceGeneration 会自动生成 services.AddSingleton<IGreetService, GreetService>()
[AutoDependencyInjection(ServiceLifetime.Singleton, InterfaceTypes = [typeof(IGreetService)])]
public class GreetService : IGreetService
{
    public string SayHello(string name) => $"hello, {name}";
}
