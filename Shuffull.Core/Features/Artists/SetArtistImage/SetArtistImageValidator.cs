using FluentValidation;
using Shuffull.Core.Models.Database;

namespace Shuffull.Core.Features.Artists.SetArtistImage;

public class SetArtistImageValidator : AbstractValidator<SetArtistImageCommand>
{
    public SetArtistImageValidator()
    {
        RuleFor(x => x.ArtistId).NotEmpty().WithMessage("artistId is required.");
        RuleFor(x => x.Source)
            .NotEmpty().WithMessage("source is required.")
            .MaximumLength(Artist.MaxImageSourceLength)
            .WithMessage($"source is longer than {Artist.MaxImageSourceLength} characters.");
        // Explicit both ways, so a producer bug that drops the file can't pass for "none found" and back the artist
        // off for a week.
        RuleFor(x => x)
            .Must(x => x.NoneFound != (x.Image is { Length: > 0 }))
            .WithName("image")
            .WithMessage("Send either an image or noneFound: true, not both or neither.");
    }
}
