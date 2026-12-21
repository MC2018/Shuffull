using System.Linq.Expressions;
using Shuffull.Core.Models.Database;
using Shuffull.Metadata.Tools;

namespace Shuffull.Core.Tools;

/// <summary>
/// The one answer to "would tags from this model be an upgrade on this song?", by model strength, by prompt
/// revision, or by lyrics the last tagger never saw. The producer's work queue
/// (GetPendingTagSongs) asks it with the tier's target model, and the write-back (ApplySongTags) asks it with the
/// model that actually ran. They used to differ: the write only checked locked songs, so a funnel running a
/// weaker model than the site's tier target had every write accepted, left the song still behind, and got it
/// handed straight back, bumping Version each time so every client re-synced it (Shuffull#40).
///
/// A song with no TagModel takes any model unless a curator locked it: UpdateSong never stamps TagModel, so a
/// locked song with none was tagged by a person and has nothing to upgrade FROM. Otherwise the model must be
/// strictly stronger than the one that produced the current tags.
///
/// Two forms of the same rule, kept side by side. ModelStrengths is a config map the database knows nothing
/// about, so the SQL form takes the strength comparison precomputed into a set of names.
/// </summary>
public static class TagUpgradeRule
{
    /// <summary>
    /// SQL form. <paramref name="atLeastAsStrongAsModel"/> is <see cref="ModelStrengths.ModelsAtLeastAsStrongAs"/>
    /// of the model being considered, so a TagModel outside it is weaker. As that method requires, callers must
    /// first short-circuit when the model is unregistered. Names compare case-insensitively, as ModelStrengths does.
    /// </summary>
    public static Expression<Func<Song, bool>> WouldUpgrade(IReadOnlyList<string> atLeastAsStrongAsModel)
    {
        var names = atLeastAsStrongAsModel.Select(n => n.ToLowerInvariant()).ToList();
        return s => s.TagModel == null ? !s.MetadataLocked : !names.Contains(s.TagModel.ToLower());
    }

    /// <summary>The same rule for one loaded song.</summary>
    public static bool WouldUpgrade(Song song, string? model, ModelStrengths strengths) =>
        song.TagModel == null
            ? !song.MetadataLocked
            : strengths.GetStrength(model) > strengths.GetStrength(song.TagModel);

    /// <summary>
    /// SQL form of "machine tags from an older prompt revision": the song is re-scored once with a model no weaker
    /// than the one that tagged it. A song with no TagModel is already covered by <see cref="WouldUpgrade(IReadOnlyList{string})"/>.
    /// A curator-locked song is left alone: UpdateSong sets its tags and Heaviness by hand while keeping the old
    /// TagModel, so a re-score would overwrite a human's decision with a prompt change.
    /// </summary>
    public static Expression<Func<Song, bool>> IsBehindRevision(int currentRevision) =>
        s => s.TagModel != null && !s.MetadataLocked && s.TagRevision < currentRevision;

    /// <summary>
    /// Write-time form: tags from <paramref name="model"/> under <paramref name="revision"/> re-score the song when
    /// they come from a newer revision and a model at least as strong as the current one. Equal strength is
    /// allowed here, unlike <see cref="WouldUpgrade(Song, string?, ModelStrengths)"/>, because the revision is the
    /// upgrade; a weaker model is not, or a re-score would quietly downgrade the song's provenance.
    /// </summary>
    public static bool WouldRescore(Song song, string? model, int revision, ModelStrengths strengths) =>
        song.TagModel != null
        && !song.MetadataLocked
        && revision > song.TagRevision
        && strengths.GetStrength(model) >= strengths.GetStrength(song.TagModel);

    /// <summary>
    /// SQL form of "tagged before its lyrics arrived": machine tags known to come from a model that had no lyrics,
    /// on a song that has lyric text now (<see cref="Song.HasLyricsText()"/>). Re-tagged once with a model no weaker
    /// than the one that tagged it, like a re-score. Only an explicit false counts: null is a song tagged before
    /// anyone recorded it, and guessing would re-bill the whole library. Curator-locked songs are left alone, as
    /// for <see cref="IsBehindRevision"/>. Shuffull#166.
    /// </summary>
    public static Expression<Func<Song, bool>> IsMissingLyrics() =>
        s => s.TagModel != null
            && !s.MetadataLocked
            && s.TaggedWithLyrics == false
            && !s.LyricsInstrumental
            && ((s.PlainLyrics != null && s.PlainLyrics.Trim() != "")
                || (s.SyncedLyrics != null && s.SyncedLyrics.Trim() != ""));

    /// <summary>
    /// Write-time form of <see cref="IsMissingLyrics"/>: the producer says it had the lyrics this time
    /// (<paramref name="taggedWithLyrics"/>), from a model at least as strong and a prompt revision no older. Same
    /// strength is fine, because the lyrics are the upgrade. A producer that doesn't say gets no lyrics re-tag, so
    /// a write from a build without the field can't clear the song's place in the queue by mistake.
    /// </summary>
    public static bool WouldAddLyrics(Song song, string? model, int revision, bool? taggedWithLyrics, ModelStrengths strengths) =>
        song.TagModel != null
        && !song.MetadataLocked
        && song.TaggedWithLyrics == false
        && taggedWithLyrics == true
        && song.HasLyricsText()
        && revision >= song.TagRevision
        && strengths.GetStrength(model) >= strengths.GetStrength(song.TagModel);
}
