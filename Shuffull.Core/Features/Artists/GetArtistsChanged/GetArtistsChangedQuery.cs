using MediatR;
using Nut.Results;

namespace Shuffull.Core.Features.Artists.GetArtistsChanged;

/// <param name="AfterDate">The <c>version</c> of the last artist the device holds; the start of time for a first sync.</param>
/// <param name="AfterId">That artist's <c>artistId</c>, so the next page starts after it even when many artists share
/// one Version. Null pages on Version after AfterDate alone.</param>
public record GetArtistsChangedQuery(DateTime AfterDate, string? AfterId = null)
    : IRequest<Result<GetArtistsChangedResponse>>;
