namespace Identity.Base.OpenIddict;

// Identity.Base can run without the roles package. Only global roles may satisfy an issuer scope policy.
internal interface IGlobalUserScopePolicy
{
    IReadOnlyDictionary<string, string> RequiredGlobalPermissionByScope { get; }
    Task<IReadOnlyList<string>> GetPermissionsAsync(Guid userId, CancellationToken cancellationToken);
}
