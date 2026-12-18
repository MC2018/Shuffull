using FluentValidation;

namespace Shuffull.Core.Features.PlayQueue.GetPlayQueueSong;

public class GetPlayQueueSongValidator : AbstractValidator<GetPlayQueueSongQuery>
{
    public GetPlayQueueSongValidator()
    {
        RuleFor(x => x.UserId)
            .NotEmpty().WithMessage("User is required.");

        RuleFor(x => x.Source)
            .Must(PlayQueueSource.IsWellFormed).WithMessage("Source must be library, playlist:<id>, jam:<id> or song:<id>.");

        RuleFor(x => x.SongId)
            .NotEmpty().WithMessage("Song ID is required.");
    }
}
