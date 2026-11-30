using System.Security.Claims;
using Identity.Base.Logging;
using Microsoft.AspNetCore.Http;
using Shouldly;

namespace Identity.Base.Tests;

public class AdminMutationAuditTests
{
    [Fact]
    public async Task MutationDoesNotRunWhenIntentCannotBeWritten()
    {
        var http = new DefaultHttpContext();
        http.Request.Method = "POST";
        http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", Guid.NewGuid().ToString())], "test"));
        var audit = new AdminMutationAudit([new UnavailableSink()]);
        var invoked = false;
        await Should.ThrowAsync<IOException>(async () =>
        {
            await audit.InvokeAsync(new DefaultEndpointFilterInvocationContext(http), _ =>
            {
                invoked = true;
                return ValueTask.FromResult<object?>(Results.NoContent());
            });
        });
        invoked.ShouldBeFalse();
    }

    private sealed class UnavailableSink : IAdminAuditSink
    {
        public Task AppendAsync(string action, Guid operationId, string actorSubject, Guid? actorId,
            Guid? targetId, object? details, CancellationToken cancellationToken) =>
            throw new IOException("Audit store unavailable.");
    }
}
