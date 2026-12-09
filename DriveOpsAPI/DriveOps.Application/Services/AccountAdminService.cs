using DriveOps.Application.DTOs;
using DriveOps.Application.Interfaces;
using FluentValidation;

namespace DriveOps.Application.Services
{
    public class AccountAdminService : IAccountAdminService
    {
        public static readonly string[] AppRoles = ["admin", "dispatcher", "driver", "customer"];

        private readonly IKeycloakAdminService _keycloak;
        private readonly IDriverRepository _driverRepository;

        public AccountAdminService(IKeycloakAdminService keycloak, IDriverRepository driverRepository)
        {
            _keycloak = keycloak;
            _driverRepository = driverRepository;
        }

        public async Task<List<AccountDto>> GetAccountsAsync(string? search, int first, int max, CancellationToken cancellationToken = default)
        {
            var users = await _keycloak.GetUsersAsync(search, first, max);
            var roleTasks = users.Select(async user => new
            {
                User = user,
                Roles = await _keycloak.GetUserRealmRolesAsync(user.Id)
            });

            var results = await Task.WhenAll(roleTasks);

            return results.Select(r => ToDto(
                    r.User.Id, r.User.Username, r.User.Email,
                    r.User.FirstName, r.User.LastName, r.User.Enabled, r.Roles))
                .ToList();
        }

        public async Task<AccountDto> CreateAccountAsync(CreateAccountDto dto, CancellationToken cancellationToken = default)
        {
            var role = NormalizeRole(dto.Role);

            var user = await _keycloak.CreateUserAsync(
                dto.Username, dto.Email, dto.FirstName, dto.LastName, dto.TemporaryPassword);

            await _keycloak.AssignRealmRoleAsync(user.Id, role);

            return ToDto(user.Id, user.Username, user.Email, user.FirstName, user.LastName, true, [role]);
        }

        public async Task<AccountDto> UpdateAccountAsync(string accountId, UpdateAccountDto dto, CancellationToken cancellationToken = default)
        {
            if (dto.FirstName != null || dto.LastName != null || dto.Email != null)
                await _keycloak.UpdateUserAsync(accountId, dto.FirstName, dto.LastName, dto.Email);

            if (dto.Enabled.HasValue)
                await _keycloak.SetUserEnabledAsync(accountId, dto.Enabled.Value);

            var user = await _keycloak.GetUserByIdAsync(accountId)
                ?? throw new KeyNotFoundException($"Account {accountId} not found.");
            var roles = await _keycloak.GetUserRealmRolesAsync(accountId);

            return ToDto(user.Id, user.Username, user.Email, user.FirstName, user.LastName, user.Enabled, roles);
        }

        public async Task<AccountDto> SetRolesAsync(string accountId, string role, CancellationToken cancellationToken = default)
        {
            var target = NormalizeRole(role);
            var current = await _keycloak.GetUserRealmRolesAsync(accountId);

            // Keep the driver role while a local driver profile is linked to the account.
            if (current.Contains("driver") && target != "driver"
                && Guid.TryParse(accountId, out var keycloakGuid)
                && await _driverRepository.GetByKeycloakIdAsync(keycloakGuid) != null)
                throw new InvalidOperationException(
                    "This account has a linked driver profile; suspend or retire the driver instead of removing the driver role.");

            // Single-role invariant: drop every other app role, then ensure the target is set.
            foreach (var existing in AppRoles.Where(r => r != target && current.Contains(r)))
                await _keycloak.RemoveRealmRoleAsync(accountId, existing);

            if (!current.Contains(target))
                await _keycloak.AssignRealmRoleAsync(accountId, target);

            var user = await _keycloak.GetUserByIdAsync(accountId)
                ?? throw new KeyNotFoundException($"Account {accountId} not found.");
            var updatedRoles = await _keycloak.GetUserRealmRolesAsync(accountId);

            return ToDto(user.Id, user.Username, user.Email, user.FirstName, user.LastName, user.Enabled, updatedRoles);
        }

        public Task ResetPasswordAsync(string accountId, string temporaryPassword, CancellationToken cancellationToken = default)
            => _keycloak.ResetPasswordAsync(accountId, temporaryPassword);

        private static string NormalizeRole(string? role)
        {
            var normalized = (role ?? string.Empty).Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(normalized) || !AppRoles.Contains(normalized))
                throw new InvalidOperationException(
                    $"Unknown role '{role}'. Allowed: {string.Join(", ", AppRoles)}.");
            return normalized;
        }

        private static AccountDto ToDto(
            string id, string username, string? email,
            string? firstName, string? lastName, bool enabled, IEnumerable<string> roles)
            => new(
                id,
                username,
                email,
                firstName,
                lastName,
                enabled,
                roles.Where(r => AppRoles.Contains(r)).Distinct().OrderBy(r => r).ToList());
    }
}
