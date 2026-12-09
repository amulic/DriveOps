namespace DriveOps.Application.Exceptions
{
    /// <summary>
    /// Raised when a Keycloak Admin REST call fails (non-success HTTP status,
    /// missing configuration, unreachable token endpoint, ...). Distinct from
    /// <see cref="InvalidOperationException"/> so callers can surface these as
    /// 502 Bad Gateway instead of mistaking them for a business conflict.
    /// </summary>
    public class KeycloakAdminException : Exception
    {
        public KeycloakAdminException(string message) : base(message) { }

        public KeycloakAdminException(string message, Exception inner) : base(message, inner) { }
    }
}
