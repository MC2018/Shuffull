using Shuffull.Core.Tools;

namespace Shuffull.Core.Tests.Tools;

/// <summary>
/// The expected ids come from running ShuffullApp's own <c>deterministicId("artist", name)</c> (<c>app/tools/pure.ts</c>)
/// under node. A Genre Jam's artist filters hold these ids, so a mismatch makes a jam match no artist on the server.
/// </summary>
public class AppArtistIdsTest
{
    [Theory]
    [InlineData("Bing Crosby", "1plxjp4q2shzq")]
    [InlineData("Billy Squier", "1kflucfsyufv3")]
    [InlineData("YOASOBI", "tdvro9ju4xm6")]
    [InlineData("Beyoncé", "gd4hw7g4daa3")]
    [InlineData("米津玄師", "qs7aop72hxqr")]
    [InlineData("🎄 Elf", "2zx07qrt2yq6j")]
    public void MatchesTheAppsId(string name, string appId) => Assert.Equal(appId, AppArtistIds.For(name));
}
