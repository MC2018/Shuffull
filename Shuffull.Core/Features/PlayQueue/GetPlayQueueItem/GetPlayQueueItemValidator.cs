using FluentValidation;

namespace Shuffull.Core.Features.PlayQueue.GetPlayQueueItem;

public class GetPlayQueueItemValidator : AbstractValidator<GetPlayQueueItemQuery>
{
    public GetPlayQueueItemValidator()
    {
        RuleFor(x => x.UserId)
            .NotEmpty().WithMessage("User is required.");

        RuleFor(x => x.PlaylistId)
            .NotEmpty().When(x => x.PlaylistId is not null).WithMessage("Playlist ID can't be empty; leave it out for the whole library.");

        RuleFor(x => x.Position)
            .GreaterThanOrEqualTo(0).WithMessage("Position can't be negative.");
    }
}
