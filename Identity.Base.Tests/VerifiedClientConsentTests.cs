using Identity.Base.Features.Authentication.Authorize;
using OpenIddict.Abstractions;
using Shouldly;

namespace Identity.Base.Tests;

public class VerifiedClientConsentTests
{
    [Theory]
    [InlineData("alice", "app", "https://app.test/callback", "read write", "https://resource.test", true)]
    [InlineData("bob", "app", "https://app.test/callback", "read write", "https://resource.test", false)]
    [InlineData("alice", "other", "https://app.test/callback", "read write", "https://resource.test", false)]
    [InlineData("alice", "app", "https://app.test/other", "read write", "https://resource.test", false)]
    [InlineData("alice", "app", "https://app.test/callback", "read extra", "https://resource.test", false)]
    [InlineData("alice", "app", "https://app.test/callback", "read write", "https://other.test", false)]
    public void HostApprovalCoversOnlyTheApprovedRequest(string subject, string client, string redirect,
        string scope, string resource, bool expected)
    {
        var approval = new VerifiedClientConsent("alice", "app", "https://app.test/callback",
            ["write", "read"], ["https://resource.test"]);
        var request = new OpenIddictRequest { ClientId = client, RedirectUri = redirect, Scope = scope, Resources = [resource] };

        approval.Covers(subject, request).ShouldBe(expected);
    }
}
