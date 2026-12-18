using FluentValidation;

namespace Shuffull.Core.Features.PlayQueue.PickNextSong;

public class PickNextSongValidator : AbstractValidator<PickNextSongCommand>
{
    public PickNextSongValidator()
    {
        RuleFor(x => x.UserId)
            .NotEmpty().WithMessage("User is required.");

        RuleFor(x => x.Source)
            .Must(PlayQueueSource.IsWellFormed).WithMessage("Source must be library, playlist:<id>, jam:<id> or song:<id>.");

        RuleFor(x => x.AfterSongId)
            .NotEmpty().When(x => x.AfterSongId is not null).WithMessage("After-song ID can't be empty; leave it out to start the queue.");
    }
}
