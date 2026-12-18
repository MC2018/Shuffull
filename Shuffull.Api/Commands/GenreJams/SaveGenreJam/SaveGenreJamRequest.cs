using Shuffull.Core.Models.Dtos;

namespace Shuffull.Api.Commands.GenreJams.SaveGenreJam;

/// <summary>
/// Body for saving a Genre Jam: the whole jam. The id is in the route. A missing filter side reads as empty. A missing
/// <see cref="LanguagesOnly"/> keeps the stored value (false for a new jam): only app builds from before the flag leave
/// it out, and they can't see it, so their save must not turn it off.
/// </summary>
public record SaveGenreJamRequest(
    string? Name,
    GenreJamFilters? Whitelists,
    GenreJamFilters? Blacklists,
    int? HeavinessMin,
    int? HeavinessMax,
    bool? LanguagesOnly = null);
