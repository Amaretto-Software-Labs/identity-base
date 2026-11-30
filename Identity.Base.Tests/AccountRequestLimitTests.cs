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
}
