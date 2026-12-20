using System.Security.Claims;
using System.Text.Json;
using Identity.Base.Features.Security;
using Identity.Base.Identity;
using Identity.Base.Logging;
using Identity.Base.Options;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Identity.Base.Features.Authentication.Passkeys;

internal static class PasskeyAccountEndpoints
{
    internal static void MapPasskeyManagement(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/users/me/passkeys")
            .WithTags("Passkeys")
            .RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = IdentityConstants.ApplicationScheme })
            .AddEndpointFilter(PasskeySession.RequireBrowserAsync)
            .AddEndpointFilter(PasskeySession.RequireAccountAsync);
        group.MapGet("", ListAsync).WithName("ListPasskeys");
        group.MapPost("/creation/options", OptionsAsync).LimitAccountRequests().WithName("MakePasskeyCreationOptions");
        group.MapPost("", CreateAsync).WithMetadata(new RequestSizeLimitAttribute(65536))
            .LimitAccountRequests().WithName("CreatePasskey");
        group.MapPut("/{id:guid}", RenameAsync).LimitAccountRequests().WithName("RenamePasskey");
        group.MapDelete("/{id:guid}", RemoveAsync).LimitAccountRequests().WithName("RemovePasskey");
    }

    private static async Task<IResult> ListAsync(HttpContext context, PasskeyRepository repository, CancellationToken token)
    {
        var rows = await repository.ForUserAsync(PasskeySession.GetUser(context).Id, token);
        return Results.Ok(rows.Select(PasskeyRepository.Summary));
    }

    private static async Task<IResult> OptionsAsync(HttpContext context, IPasskeyHandler<ApplicationUser> handler,
        PasskeyManagement management, PasskeyRepository repository, PasskeyChallenges challenges,
        IOptions<PasskeyOptions> options, CancellationToken token)
    {
        var user = PasskeySession.GetUser(context);
        if (context.User.HasClaim(ClaimTypes.AuthenticationMethod, "passkey") || !await management.HasFallbackAsync(user))
            return PasskeyErrors.Reauthenticate();
        if ((await repository.ForUserAsync(user.Id, token)).Count >= options.Value.MaxPasskeysPerUser)
            return PasskeyErrors.Conflict();

        var result = await handler.MakeCreationOptionsAsync(new PasskeyUserEntity
        {
            Id = user.Id.ToString(),
            Name = user.Email ?? user.UserName ?? user.Id.ToString(),
            DisplayName = user.DisplayName ?? user.Email ?? user.UserName ?? user.Id.ToString()
        }, context);
        await challenges.StoreAsync(context, $"add:{user.Id}", result.AttestationState!);
        return Results.Content(result.CreationOptionsJson, "application/json");
    }

    private static async Task<IResult> CreateAsync(HttpContext context, PasskeyCreationRequest request,
        IPasskeyHandler<ApplicationUser> handler, PasskeyChallenges challenges,
        PasskeyManagement management, IAuditLogger audit, CancellationToken token)
    {
        var user = PasskeySession.GetUser(context);
        if (context.User.HasClaim(ClaimTypes.AuthenticationMethod, "passkey")) return PasskeyErrors.Reauthenticate();
        if (!ValidName(request.Name) || request.Credential.ValueKind != JsonValueKind.Object) return PasskeyErrors.Invalid();
        var state = await challenges.TakeAsync(context, $"add:{user.Id}");
        if (state is null) return PasskeyErrors.Invalid();

        var result = await handler.PerformAttestationAsync(new()
        {
            HttpContext = context,
            AttestationState = state,
            CredentialJson = request.Credential.GetRawText()
        });
        if (!result.Succeeded || !result.Passkey.IsUserVerified || result.UserEntity.Id != user.Id.ToString())
            return PasskeyErrors.Invalid();

        result.Passkey.Name = request.Name.Trim();
        var saved = await management.AddAsync(user, result.Passkey, token);
        if (saved.Status != ChangeStatus.Saved) return Failure(saved.Status);

        await audit.LogAsync(AuditEventTypes.PasskeyAdded, user.Id, new { saved.Item!.Id }, token);
        return Results.Ok(saved.Item);
    }

    private static async Task<IResult> RenameAsync(HttpContext context, Guid id, PasskeyRenameRequest request,
        PasskeyManagement management, IAuditLogger audit, CancellationToken token)
    {
        if (!ValidName(request.Name)) return PasskeyErrors.Invalid();
        var user = PasskeySession.GetUser(context);
        var saved = await management.RenameAsync(user, id, request, token);
        if (saved.Status != ChangeStatus.Saved) return Failure(saved.Status);
        await audit.LogAsync(AuditEventTypes.PasskeyRenamed, user.Id, new { id }, token);
        return Results.NoContent();
    }

    private static async Task<IResult> RemoveAsync(HttpContext context, Guid id, [FromHeader(Name = "If-Match")] string stamp,
        PasskeyManagement management, IAuditLogger audit, CancellationToken token)
    {
        var user = PasskeySession.GetUser(context);
        var saved = await management.RemoveAsync(user, id, stamp.Trim('"'), token);
        if (saved.Status != ChangeStatus.Saved) return Failure(saved.Status);
        await audit.LogAsync(AuditEventTypes.PasskeyRemoved, user.Id, new { id }, token);
        return Results.NoContent();
    }

    private static bool ValidName(string? name) => !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= 100;

    private static IResult Failure(ChangeStatus status) => status switch
    {
        ChangeStatus.NoFallback => PasskeyErrors.Reauthenticate(),
        ChangeStatus.Missing => Results.NotFound(),
        _ => PasskeyErrors.Conflict()
    };
}
