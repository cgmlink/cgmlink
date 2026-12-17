using System;
using FluentValidation;

namespace CgmLink.Api.Endpoints.Insights.Insulin;

public sealed record InsulinInsightsRequest
{
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }

    public sealed class Validator : AbstractValidator<InsulinInsightsRequest>
    {
        public Validator()
        {
            RuleFor(x => x.From).LessThan(x => x.To).WithMessage(Resources.ValidationMessages.ToBeforeFrom);
        }
    }
}
