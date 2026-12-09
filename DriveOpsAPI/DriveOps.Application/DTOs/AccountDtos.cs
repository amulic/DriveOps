namespace DriveOps.Application.DTOs
{
    public record AccountDto(
        string Id,
        string Username,
        string? Email,
        string? FirstName,
        string? LastName,
        bool Enabled,
        IReadOnlyList<string> Roles);

    public class CreateAccountDto
    {
        public string Username { get; set; } = null!;
        public string? Email { get; set; }
        public string? FirstName { get; set; }
        public string? LastName { get; set; }
        public string TemporaryPassword { get; set; } = null!;
        // A DriveOps account has exactly one application role.
        public string Role { get; set; } = null!;
    }

    public class UpdateAccountDto
    {
        public string? FirstName { get; set; }
        public string? LastName { get; set; }
        public string? Email { get; set; }
        public bool? Enabled { get; set; }
    }

    public class SetAccountRolesDto
    {
        // Single role selection: assigning this replaces the account's app role.
        public string Role { get; set; } = null!;
    }

    public class ResetAccountPasswordDto
    {
        public string TemporaryPassword { get; set; } = null!;
    }
}
