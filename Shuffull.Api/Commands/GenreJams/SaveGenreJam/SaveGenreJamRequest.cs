using Shuffull.Core.Models.Dtos;

namespace Shuffull.Api.Commands.GenreJams.SaveGenreJam;

/// <summary>
/// Body for saving a Genre Jam: the whole jam. The id is in the route. A missing filter side reads as empty, and a
/// missing <see cref="LanguagesOnly"/> as false, which is what app builds from before it existed mean.
/// </summary>
public record SaveGenreJamRequest(
    string? Name,
    GenreJamFilters? Whitelists,
    GenreJamFilters? Blacklists,
    int? HeavinessMin,
    int? HeavinessMax,
    bool? LanguagesOnly = null);
