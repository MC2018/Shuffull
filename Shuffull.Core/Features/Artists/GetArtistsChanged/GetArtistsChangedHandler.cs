using MediatR;
using Microsoft.EntityFrameworkCore;
using Nut.Results;
using Shuffull.Core.Errors;
using Shuffull.Core.Models.Dtos;
using Shuffull.Core.Persistence;

namespace Shuffull.Core.Features.Artists.GetArtistsChanged;

/// <summary>
/// The app's artist sync (shuffull-workspace#183): every artist changed after the device's cursor, for any signed-in
/// user, since artists are shared rows. Today an artist changes only when it gets a photo. Pages on the keyset
/// (Version, ArtistId), which steps through a tie of any size, so the migration that gave existing artists a Version
/// can't wedge a device either way.
/// </summary>
public class GetArtistsChangedHandler(ShuffullContext context)
    : IRequestHandler<GetArtistsChangedQuery, Result<GetArtistsChangedResponse>>
{
    public const int PageSize = 500;

    public async Task<Result<GetArtistsChangedResponse>> Handle(GetArtistsChangedQuery request, CancellationToken cancellationToken)
    {
        try
        {
            var afterDate = request.AfterDate.Kind switch
            {
                DateTimeKind.Utc => request.AfterDate,
                DateTimeKind.Unspecified => DateTime.SpecifyKind(request.AfterDate, DateTimeKind.Utc),
                _ => request.AfterDate.ToUniversalTime(),
            };
            var afterId = string.IsNullOrEmpty(request.AfterId) ? null : request.AfterId;

            var artists = context.Artists.AsNoTracking();
            var rows = await (afterId is null
                    ? artists.Where(a => a.Version > afterDate)
                    : artists.Where(a => a.Version > afterDate || (a.Version == afterDate && string.Compare(a.ArtistId, afterId) > 0)))
                .OrderBy(a => a.Version)
                .ThenBy(a => a.ArtistId)
                .Take(PageSize + 1)
                .ToListAsync(cancellationToken);

            // One row past the page means another page remains.
            var endOfList = rows.Count <= PageSize;
            return Result.Ok(new GetArtistsChangedResponse(rows.Take(PageSize).Select(ArtistDto.Create).ToList(), endOfList));
        }
        catch (Exception ex)
        {
            return Result.Error<GetArtistsChangedResponse>(ResultErrors.FromException(ex, $"Could not load artists. {ex.Message}"));
        }
    }
}
