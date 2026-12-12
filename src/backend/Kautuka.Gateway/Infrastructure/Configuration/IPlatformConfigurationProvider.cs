namespace Kautuka.Gateway.Infrastructure.Configuration;

internal interface IPlatformConfigurationProvider
{
    PlatformConfiguration GetCurrent();

    MemorySettings GetMemorySettings() => GetCurrent().Memory;
}
