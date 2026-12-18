using Shuffull.Core.Services;

namespace Shuffull.Core.Tests.Infrastructure;

/// <summary>
/// Dice for the shuffle that roll a script first, then sweep [0, 1) in 37 steps, so a test can pin a pick and a run of
/// picks still reaches every song.
/// </summary>
public sealed class ScriptedShuffleRandom : IShuffleRandom
{
    private readonly Queue<double> _script = new();
    private int _sweep;

    public void Script(params double[] rolls)
    {
        _script.Clear();
        foreach (var roll in rolls)
        {
            _script.Enqueue(roll);
        }
    }

    public double Next() => _script.TryDequeue(out var roll) ? roll : _sweep++ % 37 / 37.0;
}
