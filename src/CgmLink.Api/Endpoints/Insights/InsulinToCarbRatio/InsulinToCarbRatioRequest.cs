using System;
using FluentValidation;

namespace CgmLink.Api.Endpoints.Insights.InsulinToCarbRatio;

public sealed record InsulinToCarbRatioRequest
{
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }

    public sealed class Validator : AbstractValidator<InsulinToCarbRatioRequest>
    {
        public Validator()
        {
            RuleFor(x => x.From).LessThan(x => x.To).WithMessage(Resources.ValidationMessages.ToBeforeFrom);
        }
    }
}
