using FluentValidation;

namespace Shuffull.Core.Features.OAuth.IssueOAuthGrant;

public class IssueOAuthGrantValidator : AbstractValidator<IssueOAuthGrantCommand>
{
    public IssueOAuthGrantValidator()
    {
        RuleFor(x => x.UserId).NotEmpty().WithMessage("A user is required.");
        RuleFor(x => x.ClientId).NotEmpty().WithMessage("A client is required.");
    }
}
