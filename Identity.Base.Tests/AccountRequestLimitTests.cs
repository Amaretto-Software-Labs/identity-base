using System.Net;
using Identity.Base.Features.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Shouldly;

namespace Identity.Base.Tests;

public class AccountRequestLimitTests
{
    [Fact]
    public async Task ExcessAnonymousRequestsReturn429BeforeDispatch()
    {
        using var limiter = new AccountRequestLimit(Microsoft.Extensions.Options.Options.Create(new AccountRequestLimitOptions
        {
            RequestsPerAddressPerMinute = 1,
            RequestsPerInstancePerMinute = 10
        }));
        var context = new DefaultEndpointFilterInvocationContext(new DefaultHttpContext());
        int calls = 0;
        EndpointFilterDelegate next = _ => ValueTask.FromResult<object?>(++calls);
        await limiter.InvokeAsync(context, next);
        var result = await limiter.InvokeAsync(context, next);
        ((IStatusCodeHttpResult)result!).StatusCode.ShouldBe(StatusCodes.Status429TooManyRequests);
        calls.ShouldBe(1);
    }

    [Fact]
    public async Task AddressLimitRejectionPreservesInstanceBudgetForOtherAddresses()
    {
        using var limiter = new AccountRequestLimit(Microsoft.Extensions.Options.Options.Create(new AccountRequestLimitOptions
        {
            RequestsPerAddressPerMinute = 1,
            RequestsPerInstancePerMinute = 2
        }));
        async Task<int> DispatchFromAsync(string address)
        {
            var http = new DefaultHttpContext();
            http.Connection.RemoteIpAddress = IPAddress.Parse(address);
            var result = await limiter.InvokeAsync(new DefaultEndpointFilterInvocationContext(http),
                _ => ValueTask.FromResult<object?>(Results.Ok()));
            return ((IStatusCodeHttpResult)result!).StatusCode!.Value;
        }

        (await DispatchFromAsync("192.0.2.1")).ShouldBe(StatusCodes.Status200OK);
        (await DispatchFromAsync("192.0.2.1")).ShouldBe(StatusCodes.Status429TooManyRequests);
        (await DispatchFromAsync("192.0.2.2")).ShouldBe(StatusCodes.Status200OK);
        (await DispatchFromAsync("192.0.2.3")).ShouldBe(StatusCodes.Status429TooManyRequests);
    }
}
