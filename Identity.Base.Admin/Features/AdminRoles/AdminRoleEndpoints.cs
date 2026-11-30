using Microsoft.Extensions.DependencyInjection;
using System.Security.Claims;
using System.Collections.Generic;
using System.Diagnostics;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using Identity.Base.Abstractions.Pagination;
using Identity.Base.Admin.Authorization;
using Identity.Base.Admin.Configuration;
using Identity.Base.Logging;
using Identity.Base.Admin.Diagnostics;
using Identity.Base.Admin.Options;
using Identity.Base.Extensions;
using Identity.Base.Roles;
using Identity.Base.Roles.Abstractions;
using Identity.Base.Roles.Entities;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;

namespace Identity.Base.Admin.Features.AdminRoles;

internal static class AdminRoleEndpoints
{
    public static RouteGroupBuilder MapAdminRoleEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints
            .MapGroup("/admin/roles")
            .WithTags("Admin.Roles");
        group.AddEndpointFilter((context, next) => context.HttpContext.RequestServices
            .GetRequiredService<AdminMutationAudit>().InvokeAsync(context, next));

        group.MapGet("", ListRolesAsync)
            .WithName("AdminListRoles")
            .WithSummary("Returns a paged list of roles and their permissions.")
            .Produces<PagedResult<AdminRoleSummary>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequireAuthorization(policy => policy.RequireAdminPermission("roles.read"));

        group.MapPost("", CreateRoleAsync)
            .WithName("AdminCreateRole")
            .WithSummary("Creates a new role definition with permissions.")
            .Produces<AdminRoleDetail>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequireAuthorization(policy => policy.RequireAdminPermission("roles.manage"));

        group.MapPut("/{id:guid}", UpdateRoleAsync)
            .WithName("AdminUpdateRole")
            .WithSummary("Updates role metadata and permissions.")
            .Produces<AdminRoleDetail>(StatusCodes.Status200OK)
            .ProducesValidationProblem()
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequireAuthorization(policy => policy.RequireAdminPermission("roles.manage"));

        group.MapDelete("/{id:guid}", DeleteRoleAsync)
            .WithName("AdminDeleteRole")
            .WithSummary("Deletes a role when not system and unused.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequireAuthorization(policy => policy.RequireAdminPermission("roles.manage"));

        return group;
    }

    private static async Task<IResult> ListRolesAsync(
        [AsParameters] AdminRoleListQuery query,
        IRoleDbContext roleDbContext,
        ILoggerFactory loggerFactory,
        IOptions<AdminDiagnosticsOptions> diagnosticsOptions,
        CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger(typeof(AdminRoleEndpoints).FullName!);
        var slowQueryThresholdMs = Math.Max(0, diagnosticsOptions.Value.SlowQueryThreshold.TotalMilliseconds);
        var stopwatch = Stopwatch.StartNew();

        var pageRequest = PageRequest.Create(
            query.Page,
            query.PageSize,
            query.Search,
            query.Sort is null ? null : new[] { query.Sort },
            defaultPageSize: 25,
            maxPageSize: 200);

        var rolesQuery = roleDbContext.Roles.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(pageRequest.Search))
        {
            var pattern = SearchPatternHelper.CreateSearchPattern(pageRequest.Search).ToUpperInvariant();
            rolesQuery = rolesQuery.Where(role =>
                EF.Functions.Like(role.Name.ToUpper(), pattern) ||
                EF.Functions.Like((role.Description ?? string.Empty).ToUpper(), pattern));
        }

        if (query.IsSystemRole.HasValue)
        {
            rolesQuery = rolesQuery.Where(role => role.IsSystemRole == query.IsSystemRole.Value);
        }

        var total = await rolesQuery.CountAsync(cancellationToken).ConfigureAwait(false);

        if (total == 0)
        {
            stopwatch.Stop();

            var tagsEmpty = AdminMetrics.BuildRoleQueryTags(query);
            AdminMetrics.RolesListDuration.Record(stopwatch.Elapsed.TotalMilliseconds, tagsEmpty);
            AdminMetrics.RolesListResultCount.Record(0, tagsEmpty);

            logger.LogInformation(
                "Listed admin roles in {ElapsedMs} ms (page {Page}/{PageSize}, total 0, returned 0, search={HasSearch}, system={SystemFilter}, sort={Sort})",
                stopwatch.Elapsed.TotalMilliseconds,
                pageRequest.Page,
                pageRequest.PageSize,
                string.IsNullOrWhiteSpace(pageRequest.Search) ? "false" : "true",
                query.IsSystemRole.HasValue ? (query.IsSystemRole.Value ? "system" : "custom") : "all",
                FormatSorts(query.Sort, "name"));

            return Results.Ok(PagedResult<AdminRoleSummary>.Empty(pageRequest.Page, pageRequest.PageSize));
        }

        var orderedQuery = ApplyRoleSorting(rolesQuery, pageRequest);

        var skip = pageRequest.GetSkip();

        var roles = await orderedQuery
            .Skip(skip)
            .Take(pageRequest.PageSize)
            .Select(role => new
            {
                role.Id,
                role.Name,
                role.Description,
                role.IsSystemRole,
                role.ConcurrencyStamp,
                Permissions = role.RolePermissions
                    .Select(rp => rp.Permission.Name)
                    .ToList(),
                UserCount = role.UserRoles.Count
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var summaries = roles.Select(role => new AdminRoleSummary(
            role.Id,
            role.Name,
            role.Description,
            role.IsSystemRole,
            role.ConcurrencyStamp,
            role.Permissions
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            role.UserCount)).ToList();

        stopwatch.Stop();
        var elapsedMs = stopwatch.Elapsed.TotalMilliseconds;

        var tags = AdminMetrics.BuildRoleQueryTags(query);
        AdminMetrics.RolesListDuration.Record(elapsedMs, tags);
        AdminMetrics.RolesListResultCount.Record(summaries.Count, tags);

        logger.LogInformation(
            "Listed admin roles in {ElapsedMs} ms (page {Page}/{PageSize}, total {TotalCount}, returned {ReturnedCount}, search={HasSearch}, system={SystemFilter}, sort={Sort})",
            elapsedMs,
            pageRequest.Page,
            pageRequest.PageSize,
            total,
            summaries.Count,
            string.IsNullOrWhiteSpace(pageRequest.Search) ? "false" : "true",
            query.IsSystemRole.HasValue ? (query.IsSystemRole.Value ? "system" : "custom") : "all",
            FormatSorts(query.Sort, "name"));

        if (slowQueryThresholdMs > 0 && elapsedMs > slowQueryThresholdMs)
        {
            logger.LogWarning(
                "Admin roles list query exceeded threshold: {ElapsedMs} ms > {Threshold} ms (page {Page}/{PageSize})",
                elapsedMs,
                slowQueryThresholdMs,
                pageRequest.Page,
                pageRequest.PageSize);
        }

        return Results.Ok(new PagedResult<AdminRoleSummary>(pageRequest.Page, pageRequest.PageSize, total, summaries));
    }

    private static async Task<IResult> CreateRoleAsync(
        AdminRoleCreateRequest request,
        IRoleDbContext roleDbContext,
        ClaimsPrincipal caller,
        GlobalRoleDelegation delegation,
        IAuditLogger auditLogger,
        CancellationToken cancellationToken)
    {
        request ??= new AdminRoleCreateRequest();

        var validationErrors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        var normalizedRoleName = request.Name?.Trim();
        ValidateRoleName(normalizedRoleName, validationErrors);

        var normalizedPermissions = NormalizePermissionNames(request.Permissions);
        if (validationErrors.Count > 0)
        {
            return Results.ValidationProblem(validationErrors);
        }

        if (await roleDbContext.Roles
            .AnyAsync(role => role.Name == normalizedRoleName, cancellationToken)
            .ConfigureAwait(false))
        {
            validationErrors[nameof(request.Name)] = new[] { "Role name already exists." };
            return Results.ValidationProblem(validationErrors);
        }

        var permissions = await GetPermissionsAsync(roleDbContext, normalizedPermissions, validationErrors, cancellationToken);
        if (validationErrors.Count > 0)
        {
            return Results.ValidationProblem(validationErrors);
        }

        if (!await delegation.CanManageDefinitionAsync(caller, null, normalizedRoleName, normalizedPermissions, cancellationToken))
        {
            return Results.Forbid();
        }

        var role = new Role
        {
            Name = normalizedRoleName!,
            Description = request.Description?.Trim(),
            IsSystemRole = request.IsSystemRole,
        };

        foreach (var permission in permissions)
        {
            role.RolePermissions.Add(new RolePermission
            {
                PermissionId = permission.Id
            });
        }

        roleDbContext.Roles.Add(role);
        await roleDbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await auditLogger.LogAnonymousAsync(
            AuditEventTypes.AdminRoleCreated,
            new { role.Name, role.IsSystemRole, Permissions = normalizedPermissions },
            cancellationToken).ConfigureAwait(false);

        return Results.Created($"/admin/roles/{role.Id:D}", new AdminRoleDetail(
            role.Id,
            role.Name,
            role.Description,
            role.IsSystemRole,
            role.ConcurrencyStamp,
            normalizedPermissions));
    }

    private static async Task<IResult> UpdateRoleAsync(
        Guid id,
        AdminRoleUpdateRequest request,
        IRoleDbContext roleDbContext,
        ClaimsPrincipal caller,
        GlobalRoleDelegation delegation,
        IAuditLogger auditLogger,
        CancellationToken cancellationToken)
    {
        var role = await roleDbContext.Roles
            .Include(r => r.RolePermissions)
            .ThenInclude(rp => rp.Permission)
            .FirstOrDefaultAsync(r => r.Id == id, cancellationToken)
            .ConfigureAwait(false);

        if (role is null)
        {
            return Results.NotFound();
        }

        if (!string.Equals(role.ConcurrencyStamp, request.ConcurrencyStamp, StringComparison.Ordinal))
        {
            return Results.Problem("Role was modified by another process.", statusCode: StatusCodes.Status409Conflict);
        }

        var validationErrors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        var normalizedRoleName = request.Name?.Trim();
        if (!string.IsNullOrWhiteSpace(normalizedRoleName) && !string.Equals(normalizedRoleName, role.Name, StringComparison.OrdinalIgnoreCase))
        {
            ValidateRoleName(normalizedRoleName, validationErrors);

            if (await roleDbContext.Roles
                .AnyAsync(r => r.Id != role.Id && r.Name == normalizedRoleName, cancellationToken)
                .ConfigureAwait(false))
            {
                validationErrors[nameof(request.Name)] = new[] { "Role name already exists." };
            }

            if (role.IsSystemRole)
            {
                validationErrors[nameof(request.Name)] = new[] { "System roles cannot be renamed." };
            }
        }

        if (role.IsSystemRole && request.IsSystemRole.HasValue && !request.IsSystemRole.Value)
        {
            validationErrors[nameof(request.IsSystemRole)] = new[] { "System roles cannot be downgraded." };
        }

        var normalizedPermissions = NormalizePermissionNames(request.Permissions);
        if (validationErrors.Count > 0)
        {
            return Results.ValidationProblem(validationErrors);
        }

        var permissions = await GetPermissionsAsync(roleDbContext, normalizedPermissions, validationErrors, cancellationToken);
        if (validationErrors.Count > 0)
        {
            return Results.ValidationProblem(validationErrors);
        }

        var existingPermissions = role.RolePermissions.Select(grant => grant.Permission.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var changingRoleIdentity = (!string.IsNullOrWhiteSpace(normalizedRoleName)
                && !string.Equals(role.Name, normalizedRoleName, StringComparison.OrdinalIgnoreCase))
            || (request.IsSystemRole.HasValue && request.IsSystemRole.Value != role.IsSystemRole);
        if (changingRoleIdentity)
        {
            existingPermissions.UnionWith(normalizedPermissions);
        }
        else
        {
            existingPermissions.SymmetricExceptWith(normalizedPermissions);
        }
        if (!await delegation.CanManageDefinitionAsync(caller, role, normalizedRoleName, existingPermissions, cancellationToken))
        {
            return Results.Forbid();
        }

        if (!string.IsNullOrWhiteSpace(normalizedRoleName) && !string.Equals(normalizedRoleName, role.Name, StringComparison.OrdinalIgnoreCase) && !role.IsSystemRole)
        {
            role.Name = normalizedRoleName;
        }

        if (!string.IsNullOrWhiteSpace(request.Description))
        {
            role.Description = request.Description.Trim();
        }

        if (request.IsSystemRole.HasValue)
        {
            role.IsSystemRole = request.IsSystemRole.Value;
        }

        role.ConcurrencyStamp = Guid.NewGuid().ToString("N");

        var desiredPermissionIds = new HashSet<Guid>(permissions.Select(p => p.Id));
        foreach (var assignment in role.RolePermissions.ToList())
        {
            if (!desiredPermissionIds.Contains(assignment.PermissionId))
            {
                role.RolePermissions.Remove(assignment);
            }
        }

        var currentPermissionIds = role.RolePermissions.Select(rp => rp.PermissionId).ToHashSet();
        foreach (var permission in permissions)
        {
            if (currentPermissionIds.Add(permission.Id))
            {
                role.RolePermissions.Add(new RolePermission
                {
                    RoleId = role.Id,
                    PermissionId = permission.Id
                });
            }
        }

        try
        {
            await roleDbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Problem("Role was modified by another process.", statusCode: StatusCodes.Status409Conflict);
        }

        await auditLogger.LogAnonymousAsync(
            AuditEventTypes.AdminRoleUpdated,
            new { role.Id, role.Name, role.IsSystemRole, Permissions = normalizedPermissions },
            cancellationToken).ConfigureAwait(false);

        return Results.Ok(new AdminRoleDetail(
            role.Id,
            role.Name,
            role.Description,
            role.IsSystemRole,
            role.ConcurrencyStamp,
            normalizedPermissions));
    }

    private static async Task<IResult> DeleteRoleAsync(
        Guid id,
        IRoleDbContext roleDbContext,
        ClaimsPrincipal caller,
        GlobalRoleDelegation delegation,
        IAuditLogger auditLogger,
        CancellationToken cancellationToken)
    {
        var role = await roleDbContext.Roles.Include(item => item.RolePermissions).ThenInclude(grant => grant.Permission)
            .FirstOrDefaultAsync(r => r.Id == id, cancellationToken)
            .ConfigureAwait(false);

        if (role is null)
        {
            return Results.NotFound();
        }

        if (role.IsSystemRole)
        {
            return Results.Problem("System roles cannot be deleted.", statusCode: StatusCodes.Status409Conflict);
        }

        if (!await delegation.CanManageDefinitionAsync(caller, role, null,
            role.RolePermissions.Select(grant => grant.Permission.Name), cancellationToken))
        {
            return Results.Forbid();
        }

        if (!roleDbContext.Database.IsRelational() && (roleDbContext is not IdentityRolesDbContext
            || roleDbContext.Database.ProviderName != "Microsoft.EntityFrameworkCore.InMemory"))
        {
            return Results.Problem("This non-relational role store cannot guarantee atomic unused-role deletion.",
                statusCode: StatusCodes.Status409Conflict);
        }

        if (!await TryDeleteUnusedRoleAsync(roleDbContext, role, cancellationToken))
        {
            return Results.Problem("Role was modified or assigned and cannot be deleted.", statusCode: StatusCodes.Status409Conflict);
        }

        await auditLogger.LogAnonymousAsync(
            AuditEventTypes.AdminRoleDeleted,
            new { role.Id, role.Name },
            cancellationToken).ConfigureAwait(false);

        return Results.NoContent();
    }

    private static async Task<bool> TryDeleteUnusedRoleAsync(IRoleDbContext db, Role role, CancellationToken cancellationToken)
    {
        var unusedVersion = db.Roles.Where(candidate => candidate.Id == role.Id
            && candidate.ConcurrencyStamp == role.ConcurrencyStamp && !candidate.IsSystemRole
            && !db.UserRoles.Any(assignment => assignment.RoleId == candidate.Id)
            && !db.ServicePrincipalRoles.Any(assignment => assignment.RoleId == candidate.Id));

        if (db.Database.IsRelational())
        {
            try
            {
                return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
                    var removed = await unusedVersion.ExecuteDeleteAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    return removed == 1;
                });
            }
            catch (DbException)
            {
                // A concurrent FK insert may abort the transaction instead of producing a zero row count.
                if (await unusedVersion.AnyAsync(cancellationToken)) throw;
                return false;
            }
        }

        // The built-in in-memory context enforces the unused-role check at commit,
        // under the same lock used by both assignment types.
        db.Roles.Remove(role);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
    }

    private static void ValidateRoleName(string? name, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            errors[nameof(AdminRoleCreateRequest.Name)] = new[] { "Role name is required." };
            return;
        }

        if (name.Trim().Length > 128)
        {
            errors[nameof(AdminRoleCreateRequest.Name)] = new[] { "Role name exceeds the maximum length of 128 characters." };
        }
    }

    private static IReadOnlyList<string> NormalizePermissionNames(IEnumerable<string>? permissions)
    {
        if (permissions is null)
        {
            return Array.Empty<string>();
        }

        return permissions
            .Where(permission => !string.IsNullOrWhiteSpace(permission))
            .Select(permission => permission.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(permission => permission, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static async Task<List<Permission>> GetPermissionsAsync(
        IRoleDbContext roleDbContext,
        IReadOnlyList<string> permissionNames,
        Dictionary<string, string[]> errors,
        CancellationToken cancellationToken)
    {
        if (permissionNames.Count == 0)
        {
            return new List<Permission>();
        }

        var permissions = await roleDbContext.Permissions
            .Where(permission => permissionNames.Contains(permission.Name))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (permissions.Count != permissionNames.Count)
        {
            var missing = permissionNames.Except(permissions.Select(p => p.Name), StringComparer.OrdinalIgnoreCase).ToArray();
            errors[nameof(AdminRoleCreateRequest.Permissions)] = new[] { $"Unknown permissions: {string.Join(", ", missing)}" };
        }

        return permissions;
    }

    private static IOrderedQueryable<Role> ApplyRoleSorting(IQueryable<Role> source, PageRequest request)
    {
        IOrderedQueryable<Role>? ordered = null;

        if (request.Sorts.Count > 0)
        {
            foreach (var sort in request.Sorts)
            {
                var key = sort.Field.ToLowerInvariant();
                ordered = key switch
                {
                    "name" => ApplyRoleOrder(source, ordered, role => role.Name, sort.Direction),
                    "usercount" => ApplyRoleOrder(source, ordered, role => role.UserRoles.Count, sort.Direction),
                    _ => ordered
                };

                if (ordered is not null)
                {
                    source = ordered;
                }
            }
        }

        ordered ??= source.OrderBy(role => role.Name);
        return ordered.ThenBy(role => role.Id);
    }

    private static IOrderedQueryable<Role> ApplyRoleOrder<T>(
        IQueryable<Role> source,
        IOrderedQueryable<Role>? ordered,
        Expression<Func<Role, T>> keySelector,
        SortDirection direction)
    {
        if (ordered is null)
        {
            return direction == SortDirection.Descending
                ? source.OrderByDescending(keySelector)
                : source.OrderBy(keySelector);
        }

        return direction == SortDirection.Descending
            ? ordered.ThenByDescending(keySelector)
            : ordered.ThenBy(keySelector);
    }

    private static string FormatSorts(string? sort, string defaultSort)
        => !string.IsNullOrWhiteSpace(sort)
            ? sort
            : defaultSort;

internal sealed class AdminRoleListQuery
{
    public int? Page { get; set; }

    public int? PageSize { get; set; }

    public string? Search { get; set; }

    public bool? IsSystemRole { get; set; }

    public string? Sort { get; set; }
}

    internal sealed record AdminRoleSummary(
        Guid Id,
        string Name,
        string? Description,
        bool IsSystemRole,
        string ConcurrencyStamp,
        IReadOnlyList<string> Permissions,
        int UserCount);

    private sealed record AdminRoleDetail(
        Guid Id,
        string Name,
        string? Description,
        bool IsSystemRole,
        string ConcurrencyStamp,
        IReadOnlyList<string> Permissions);

    private sealed class AdminRoleCreateRequest
    {
        public string Name { get; init; } = string.Empty;
        public string? Description { get; init; }
        public bool IsSystemRole { get; init; }
        public IList<string>? Permissions { get; init; }
    }

    private sealed class AdminRoleUpdateRequest
    {
        public string ConcurrencyStamp { get; init; } = string.Empty;
        public string? Name { get; init; }
        public string? Description { get; init; }
        public bool? IsSystemRole { get; init; }
        public IList<string>? Permissions { get; init; }
    }
}
