using FluentValidation;

namespace Shuffull.Core.Features.Artists.GetArtistsChanged;

public class GetArtistsChangedValidator : AbstractValidator<GetArtistsChangedQuery>
{
    /// <summary>Artist ids are generated ids; anything far longer is not one.</summary>
    public const int MaxIdLength = 64;

    public GetArtistsChangedValidator()
    {
        RuleFor(x => x.AfterId)
            .MaximumLength(MaxIdLength)
            .WithMessage($"afterId is longer than {MaxIdLength} characters.");
    }
}
