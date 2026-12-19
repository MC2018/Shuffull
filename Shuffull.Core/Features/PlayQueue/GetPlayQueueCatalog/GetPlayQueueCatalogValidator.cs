using FluentValidation;

namespace Shuffull.Core.Features.PlayQueue.GetPlayQueueCatalog;

public class GetPlayQueueCatalogValidator : AbstractValidator<GetPlayQueueCatalogQuery>
{
    public GetPlayQueueCatalogValidator()
    {
        RuleFor(x => x.UserId)
            .NotEmpty().WithMessage("User is required.");
    }
}
