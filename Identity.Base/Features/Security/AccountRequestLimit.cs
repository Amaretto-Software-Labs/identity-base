using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Identity.Base.Features.Security;

public sealed class AccountRequestLimitOptions
{
    public int RequestsPerAddressPerMinute { get; set; } = 30;
    public int RequestsPerInstancePerMinute { get; set; } = 1500;
}

public sealed class AccountRequestLimit : IEndpointFilter, IDisposable
{
    private readonly PartitionedRateLimiter<HttpContext> _limiter;

    public AccountRequestLimit(IOptions<AccountRequestLimitOptions> settings)
    {
        var options = settings.Value;
        _limiter = PartitionedRateLimiter.CreateChained(
            FixedWindow(context => context.Connection.RemoteIpAddress?.ToString() ?? "local", options.RequestsPerAddressPerMinute),
            FixedWindow(_ => "instance", options.RequestsPerInstancePerMinute));
    }

    private static PartitionedRateLimiter<HttpContext> FixedWindow(Func<HttpContext, string> key, int limit) =>
        PartitionedRateLimiter.Create<HttpContext, string>(context =>
            RateLimitPartition.GetFixedWindowLimiter(key(context), _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = limit,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        using var lease = _limiter.AttemptAcquire(context.HttpContext);
        if (lease.IsAcquired)
        {
            return await next(context);
        }

        context.HttpContext.Response.Headers.RetryAfter = "60";
        return Results.StatusCode(StatusCodes.Status429TooManyRequests);
    }

    public void Dispose() => _limiter.Dispose();
}

public static class AccountRequestLimitExtensions
{
    public static RouteHandlerBuilder LimitAccountRequests(this RouteHandlerBuilder builder) =>
        builder.AddEndpointFilter((ctx, next) => ctx.HttpContext.RequestServices.GetRequiredService<AccountRequestLimit>().InvokeAsync(ctx, next));
}
