using FluentValidation;

namespace Shuffull.Core.Features.OAuth.RefreshOAuthGrant;

public class RefreshOAuthGrantValidator : AbstractValidator<RefreshOAuthGrantCommand>
{
    public RefreshOAuthGrantValidator()
    {
        RuleFor(x => x.RefreshToken).NotEmpty().WithMessage("refresh_token is required.");
        RuleFor(x => x.ClientId).NotEmpty().WithMessage("A client is required.");
    }
}
