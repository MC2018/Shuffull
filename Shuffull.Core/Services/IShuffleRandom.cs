namespace Shuffull.Core.Services;

/// <summary>
/// The shuffle's dice, behaving like the app's <c>Math.random</c>: a number in [0, 1). An interface so a test can pin
/// the pick (Shuffull#157).
/// </summary>
public interface IShuffleRandom
{
    double Next();
}

public sealed class SystemShuffleRandom : IShuffleRandom
{
    public double Next() => Random.Shared.NextDouble();
}
