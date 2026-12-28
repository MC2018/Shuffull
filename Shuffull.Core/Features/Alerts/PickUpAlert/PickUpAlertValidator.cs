using FluentValidation;

namespace Shuffull.Core.Features.Alerts.PickUpAlert;

public class PickUpAlertValidator : AbstractValidator<PickUpAlertCommand>
{
    public PickUpAlertValidator()
    {
        RuleFor(x => x.Key)
            .NotEmpty().WithMessage("The alert key is required.");

        RuleFor(x => x.Level)
            .GreaterThan(0).WithMessage("The alert level the thread was given is required.");
    }
}
