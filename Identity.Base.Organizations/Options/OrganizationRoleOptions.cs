using System;
using System.Collections.Generic;
using System.Linq;
using Identity.Base.Abstractions;
using Identity.Base.Organizations.Authorization;

namespace Identity.Base.Organizations.Options;

public sealed class OrganizationRoleOptions
{
    private string? _ownerRoleName;
    private string? _managerRoleName;
    private string? _memberRoleName;

    public int NameMaxLength { get; set; } = 128;

    public int DescriptionMaxLength { get; set; } = 512;

    /// <summary>Catalog permissions that an organization role may grant to its members.</summary>
    public List<string> AssignablePermissions { get; set; } =
    [
        UserOrganizationPermissions.OrganizationsRead,
        UserOrganizationPermissions.OrganizationsManage,
        UserOrganizationPermissions.OrganizationMembersRead,
        UserOrganizationPermissions.OrganizationMembersManage,
        UserOrganizationPermissions.OrganizationRolesRead,
        UserOrganizationPermissions.OrganizationRolesManage
    ];

    internal bool CanGrantPermission(string name) =>
        !ContainsReservedPermission(name) && AssignablePermissions.Contains(name, StringComparer.OrdinalIgnoreCase);

    // Permission claims can contain several identifiers. Legacy catalog entries
    // must not introduce the reserved grant when a consumer splits a claim.
    internal static bool ContainsReservedPermission(string? name) =>
        name?.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Contains(IdentityAdminScope.Name, StringComparer.OrdinalIgnoreCase) == true;

    internal bool HasReservedSeedGrant() =>
        DefaultRoles?.Any(role => role.Permissions?.Any(ContainsReservedPermission) == true) == true;

    public List<OrganizationRoleDefinitionOptions> DefaultRoles { get; set; } =
    [
        OrganizationRoleDefinitionOptions.CreateOwner(),
        OrganizationRoleDefinitionOptions.CreateManager(),
        OrganizationRoleDefinitionOptions.CreateMember()
    ];

    public string OwnerRoleName
    {
        get => _ownerRoleName ?? ResolveDefaultName(OrganizationRoleDefaultType.Owner) ?? "OrgOwner";
        set => _ownerRoleName = NormalizeName(value, "OrgOwner");
    }

    public string ManagerRoleName
    {
        get => _managerRoleName ?? ResolveDefaultName(OrganizationRoleDefaultType.Manager) ?? "OrgManager";
        set => _managerRoleName = NormalizeName(value, "OrgManager");
    }

    public string MemberRoleName
    {
        get => _memberRoleName ?? ResolveDefaultName(OrganizationRoleDefaultType.Member) ?? "OrgMember";
        set => _memberRoleName = NormalizeName(value, "OrgMember");
    }

    private string? ResolveDefaultName(OrganizationRoleDefaultType type) =>
        DefaultRoles.FirstOrDefault(role => role.DefaultType == type)?.Name;

    private static string NormalizeName(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        return value.Trim();
    }
}
