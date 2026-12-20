using Identity.Base.Options;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;

namespace Identity.Base.Features.Authentication.Passkeys;

/// <summary>Hosts with multiple replicas can provide a shared store with atomic, single-use reads.</summary>
public interface IPasskeyChallengeStore
{
    Task StoreAsync(string key, string state, TimeSpan lifetime, CancellationToken cancellationToken);
    Task<string?> TakeAsync(string key, CancellationToken cancellationToken);
}

internal sealed class LocalPasskeyChallengeStore : IPasskeyChallengeStore, IDisposable
{
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 8192 });
    private readonly object _gate = new();

    public Task StoreAsync(string key, string state, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        _cache.Set(key, state, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = lifetime });
        return Task.CompletedTask;
    }

    public Task<string?> TakeAsync(string key, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var state = _cache.Get<string>(key);
            _cache.Remove(key);
            return Task.FromResult(state);
        }
    }

    public void Dispose() => _cache.Dispose();
}

internal sealed class PasskeyChallenges(IPasskeyChallengeStore store, IOptions<PasskeyOptions> options)
{
    // Use a dedicated cookie so a WebAuthn prompt never overwrites a pending MFA challenge.
    private const string Cookie = "__Host-IdentityBase.Passkey";

    public async Task StoreAsync(HttpContext context, string purpose, string state)
    {
        var handle = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var lifetime = TimeSpan.FromSeconds(options.Value.AuthenticatorTimeoutSeconds);
        await store.StoreAsync(Key(context, purpose, handle), state, lifetime, context.RequestAborted);
        context.Response.Cookies.Append(Cookie, handle, CookieOptionsFor(lifetime));
    }

    public Task<string?> TakeAsync(HttpContext context, string purpose)
    {
        context.Response.Cookies.Delete(Cookie, CookieOptionsFor(null));
        return context.Request.Cookies.TryGetValue(Cookie, out var handle) && handle.Length == 43
            ? store.TakeAsync(Key(context, purpose, handle), context.RequestAborted)
            : Task.FromResult<string?>(null);
    }

    private static string Key(HttpContext context, string purpose, string handle) =>
        $"{handle}|{context.Request.Headers.Origin}|{purpose}";

    private static CookieOptions CookieOptionsFor(TimeSpan? lifetime) =>
        new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = lifetime };
}
