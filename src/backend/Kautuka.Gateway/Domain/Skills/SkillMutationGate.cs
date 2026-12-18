namespace Kautuka.Gateway.Domain.Skills;

// Package files and catalogue ownership are committed separately. All runtime writers
// must hold this gate from their final ownership check until both writes complete.
internal sealed class SkillMutationGate : IDisposable
{
    private static readonly SemaphoreSlim writers = new(1, 1);
    private int released;

    private SkillMutationGate() { }

    public static async Task<SkillMutationGate> EnterAsync(CancellationToken ct)
    {
        await writers.WaitAsync(ct).ConfigureAwait(false);
        return new SkillMutationGate();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref released, 1) == 0) writers.Release();
    }
}
