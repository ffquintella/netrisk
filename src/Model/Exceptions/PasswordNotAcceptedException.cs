using System;

namespace Model.Exceptions;

/// <summary>
/// A password was presented to be written for an account that signs in with a security key (S60, T435). The account has
/// no password, and every path that writes one is refused inside <c>UsersService.ChangePassword</c>: the self-service
/// route (409), the website's reset applied by the sync (rejected, not retried), and the console.
/// </summary>
public class PasswordNotAcceptedException : Exception
{
    public const string Rule = "password_not_accepted_security_key_account";

    public int UserId { get; }

    public PasswordNotAcceptedException(int userId)
        : base($"User {userId} signs in with a security key; the account has no password to set.")
    {
        UserId = userId;
    }
}
