using System.Text.Json;

namespace Identity.Base.Features.Authentication.Passkeys;

internal sealed record PasskeyOptionsRequest(string ClientId);
internal sealed record PasskeyAuthenticationRequest(string ClientId, JsonElement Credential);
internal sealed record PasskeyCreationRequest(string Name, JsonElement Credential);
internal sealed record PasskeyRenameRequest(string Name, string ConcurrencyStamp);
internal sealed record PasskeySummary(Guid Id, string? Name, DateTimeOffset CreatedAt, string ConcurrencyStamp);

internal static class PasskeyErrors
{
    public static IResult Invalid() => Results.Problem("The passkey request could not be completed.",
        statusCode: StatusCodes.Status400BadRequest, extensions: new Dictionary<string, object?> { ["code"] = "invalid_passkey" });

    public static IResult Reauthenticate() => Results.Problem("Sign in again using a password or linked provider.",
        statusCode: StatusCodes.Status403Forbidden, extensions: new Dictionary<string, object?> { ["code"] = "reauthenticate" });

    public static IResult Conflict() => Results.Problem("Passkeys changed. Refresh the list and try again.",
        statusCode: StatusCodes.Status409Conflict);
}
