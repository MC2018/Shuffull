using FluentValidation;

namespace Shuffull.Core.Features.PlayQueue.DescribePlayQueueSource;

public class DescribePlayQueueSourceValidator : AbstractValidator<DescribePlayQueueSourceQuery>
{
    public DescribePlayQueueSourceValidator()
    {
        RuleFor(x => x.UserId)
            .NotEmpty().WithMessage("User is required.");

        RuleFor(x => x.Source)
            .Must(PlayQueueSource.IsWellFormed).WithMessage("Source must be library, playlist:<id>, jam:<id> or song:<id>.");
    }
}
