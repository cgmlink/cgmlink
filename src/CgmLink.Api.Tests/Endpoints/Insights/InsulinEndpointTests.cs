using System;
using System.Threading;
using System.Threading.Tasks;
using CgmLink.Api.Endpoints.Insights.Insulin;
using CgmLink.Api.Services;
using CgmLink.Identity.Authentication;
using Microsoft.AspNetCore.Http.HttpResults;
using Moq;
using NUnit.Framework;

namespace CgmLink.Api.Tests.Endpoints.Insights;

[TestFixture]
public sealed class InsulinEndpointTests
{
    private Mock<ICurrentUser> _currentUser;
    private Mock<IInsightsService> _service;
    private Guid _userId;

    [SetUp]
    public void SetUp()
    {
        _userId = Guid.NewGuid();
        _currentUser = new Mock<ICurrentUser>();
        _currentUser.Setup(u => u.GetUserId()).Returns(_userId);
        _service = new Mock<IInsightsService>();
        _service.Setup(s => s.GetInsulinInsightsAsync(It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(),
            It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>())).ReturnsAsync(new InsulinInsightsResponse());
    }

    [Test]
    public async Task HandleAsync_Returns_Service_Totals_And_Forwards_Period_User_And_Cancellation()
    {
        var to = DateTimeOffset.UtcNow;
        var from = to.AddDays(-14);
        var totals = new InsulinInsightsResponse { TotalBasalUnits = 24m, TotalBolusUnits = 18.5m };
        using var cancellation = new CancellationTokenSource();
        _service.Setup(s => s.GetInsulinInsightsAsync(_userId, from, to, cancellation.Token)).ReturnsAsync(totals);

        var result = await Endpoint.HandleAsync(new InsulinInsightsRequest { From = from, To = to },
            new InsulinInsightsRequest.Validator(), _currentUser.Object, _service.Object, cancellation.Token);

        Assert.That(result.Result, Is.TypeOf<Ok<InsulinInsightsResponse>>());
        Assert.That(((Ok<InsulinInsightsResponse>)result.Result).Value, Is.SameAs(totals));
        _service.Verify(s => s.GetInsulinInsightsAsync(_userId, from, to, cancellation.Token), Times.Once);
    }

    [Test]
    public async Task HandleAsync_Defaults_To_Seven_Days_Ending_Now()
    {
        var before = DateTimeOffset.UtcNow;
        await HandleAsync(new InsulinInsightsRequest());
        var after = DateTimeOffset.UtcNow;

        _service.Verify(s => s.GetInsulinInsightsAsync(_userId,
            It.Is<DateTimeOffset>(from => from >= before.AddDays(-7) && from <= after.AddDays(-7)),
            It.Is<DateTimeOffset>(to => to >= before && to <= after), CancellationToken.None), Times.Once);
    }

    [TestCase(0)]
    [TestCase(1)]
    public async Task HandleAsync_Rejects_Equal_Or_Reversed_Dates(int daysAfterTo)
    {
        var to = DateTimeOffset.UtcNow;
        var result = await HandleAsync(new InsulinInsightsRequest { From = to.AddDays(daysAfterTo), To = to });

        Assert.That(result.Result, Is.TypeOf<ValidationProblem>());
        _service.VerifyNoOtherCalls();
    }

    [Test]
    public void HandleAsync_Does_Not_Call_Service_When_User_Is_Unauthorized()
    {
        _currentUser.Setup(u => u.GetUserId()).Throws<UnauthorizedAccessException>();

        Assert.That(async () => await HandleAsync(new InsulinInsightsRequest()), Throws.TypeOf<UnauthorizedAccessException>());
        _service.VerifyNoOtherCalls();
    }

    private Task<Results<Ok<InsulinInsightsResponse>, ValidationProblem, UnauthorizedHttpResult>> HandleAsync(
        InsulinInsightsRequest request) => Endpoint.HandleAsync(request, new InsulinInsightsRequest.Validator(),
            _currentUser.Object, _service.Object);
}
