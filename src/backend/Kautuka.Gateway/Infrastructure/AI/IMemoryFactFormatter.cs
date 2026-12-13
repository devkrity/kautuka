namespace Kautuka.Gateway.Infrastructure.AI;

internal interface IMemoryFactFormatter
{
    string Format(InjectedMemoryFact fact, MemorySettings? settings = null);
}
