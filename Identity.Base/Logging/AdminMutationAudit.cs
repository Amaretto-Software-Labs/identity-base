using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace Identity.Base.Logging;

public sealed record AdminMutationAuditDetails(Guid OperationId, string Operation, string? Target, int? StatusCode);

public sealed class AdminMutationAudit(IEnumerable<IAdminAuditSink> registeredSinks)
{
    private readonly IAdminAuditSink[] _sinks = registeredSinks.ToArray();
    private readonly Guid _operationId = Guid.NewGuid();

    public async Task AppendAsync(HttpContext context, string action, Guid? target, object? details, CancellationToken cancellationToken)
    {
        var actor = context.User;
        var subject = actor.FindFirstValue("sub") ?? actor.FindFirstValue(ClaimTypes.NameIdentifier);
        if (_sinks.Length == 0 || string.IsNullOrWhiteSpace(subject) || actor.Identity?.IsAuthenticated != true)
        {
            throw new InvalidOperationException("Administrative mutations require an authenticated actor and a durable audit sink.");
        }

        Guid? actorId = Guid.TryParse(subject, out var id) ? id : null;
        foreach (var sink in _sinks)
        {
            await sink.AppendAsync(action, _operationId, subject, actorId, target, details, cancellationToken);
        }
    }

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        var method = context.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method))
        {
            return await next(invocation);
        }

        var operation = method + " " + (context.GetEndpoint() as Microsoft.AspNetCore.Routing.RouteEndpoint)?.RoutePattern.RawText;
        var routeTarget = context.Request.RouteValues["id"]?.ToString();
        var intent = new AdminMutationAuditDetails(_operationId, operation, routeTarget, null);
        await AppendAsync(context, "admin.mutation.requested", null, intent, context.RequestAborted);

        object? result;
        try
        {
            result = await next(invocation);
        }
        catch
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await AppendAsync(context, "admin.mutation.failed", null, intent with { StatusCode = 500 }, timeout.Token);
            throw;
        }

        context.Response.OnStarting(async () =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await AppendAsync(context, "admin.mutation.completed", null,
                intent with { StatusCode = context.Response.StatusCode }, timeout.Token);
        });
        return result;
    }
}
