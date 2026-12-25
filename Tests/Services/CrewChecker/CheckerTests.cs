using System;
using System.Collections.Generic;
using System.ServiceModel;
using System.Threading.Tasks;
using CrewChecker;
using EBuEf2IVU.Services.CrewChecker;
using EBuEf2IVU.Shareds.TestsBase;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace EBuEf2IVU.CrewCheckerTests;

public class CheckerTests
    : Base
{
    #region Private Fields

    private static readonly string[] tripNumbers = ["15521", "ABC", "15521"];

    #endregion Private Fields

    #region Public Methods

    [Fact]
    public async Task GetCrewingElementsAsync_ChannelThrowsCommunicationException_ThrowsCommunicationException()
    {
        var channelMock = new Mock<CrewOnTripPortTypeChannel>();

        channelMock
            .Setup(c => c.exportCrewAssignmentsForTripsAsync(It.IsAny<exportCrewAssignmentsForTrips>()))
            .ThrowsAsync(new CommunicationException("No server available."));

        var checker = CreateChecker(channelMock);

        // The null entry is intentional, the checker has to skip it.
        await Assert.ThrowsAsync<CommunicationException>(() => checker.GetCrewingElementsAsync(
            tripNumbers: ["15521", "ABC", "", default(string?)!, "15521"],
            date: new DateTime(2024, 01, 11),
            cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task GetCrewingElementsAsync_ErrorResponse_ThrowsApplicationException()
    {
        var checker = CreateChecker(new exportCrewAssignmentsResponse
        {
            error = new exportError { code = "1", description = "Unknown trip" },
        }, out _, out _);

        var exception = await Assert.ThrowsAsync<ApplicationException>(() => checker.GetCrewingElementsAsync(
            tripNumbers: ["15521"],
            date: new DateTime(2024, 01, 11),
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.Contains("Unknown trip", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetCrewingElementsAsync_NoValidTripNumbers_DoesNotCallChannel()
    {
        var checker = CreateChecker(new exportCrewAssignmentsResponse { tripAssignment = [] },
            out _, out var channelMock);

        // The null entry is intentional, the checker has to skip it.
        var result = await checker.GetCrewingElementsAsync(
            tripNumbers: ["", " ", default(string?)!],
            date: new DateTime(2024, 01, 11),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Null(result);

        channelMock.Verify(
            c => c.exportCrewAssignmentsForTripsAsync(It.IsAny<exportCrewAssignmentsForTrips>()),
            Times.Never);
    }

    [Fact]
    public async Task GetCrewingElementsAsync_TripNumbers_SendsRequestWithValidTripNumbers()
    {
        var checker = CreateChecker(new exportCrewAssignmentsResponse { tripAssignment = [] },
            out var sentRequests, out var channelMock);

        // The null entry is intentional, the checker has to skip it.
        var result = await checker.GetCrewingElementsAsync(
            tripNumbers: ["15521", "ABC", "", default(string?)!, "15521"],
            date: new DateTime(2024, 01, 11),
            cancellationToken: TestContext.Current.CancellationToken);

        var request = Assert.Single(sentRequests).exportCrewAssignmentsForTripsRequest;

        Assert.Equal("DIV", request.division);
        Assert.Equal("PL", request.planningLevel);
        Assert.Equal(new DateTime(2024, 01, 11), request.from);
        Assert.Equal(new DateTime(2024, 01, 11), request.to);
        Assert.Equal(tripNumbers, request.tripNumbers);
        Assert.False(request.withPassengers);
        Assert.NotNull(result);
        Assert.Empty(result);

        channelMock.Verify(c => c.Dispose(), Times.Once);
    }

    #endregion Public Methods

    #region Private Methods

    private static Checker CreateChecker(exportCrewAssignmentsResponse response,
        out List<exportCrewAssignmentsForTrips> sentRequests, out Mock<CrewOnTripPortTypeChannel> channelMock)
    {
        var requests = new List<exportCrewAssignmentsForTrips>();
        sentRequests = requests;

        channelMock = new Mock<CrewOnTripPortTypeChannel>();

        channelMock
            .Setup(c => c.exportCrewAssignmentsForTripsAsync(It.IsAny<exportCrewAssignmentsForTrips>()))
            .Callback<exportCrewAssignmentsForTrips>(requests.Add)
            .ReturnsAsync(new exportCrewAssignmentsForTripsResponse(response));

        var result = CreateChecker(channelMock);

        return result;
    }

    private static Checker CreateChecker(Mock<CrewOnTripPortTypeChannel> channelMock)
    {
        var result = new Checker(NullLogger<Checker>.Instance);

        result.Initialize(
            host: "localhost",
            port: 80,
            isHttps: false,
            username: "user",
            password: "password",
            path: "intf.crewontrip.impl/CrewOnTripWebFacadeBean",
            division: "DIV",
            planningLevel: "PL",
            retryTime: default);

        var channel = channelMock.Object;
        result.SetChannelProvider(() => channel);

        return result;
    }

    #endregion Private Methods
}
