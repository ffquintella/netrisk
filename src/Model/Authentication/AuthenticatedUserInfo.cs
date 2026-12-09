using System.Collections.Generic;
using LiteDB;

namespace Model.Authentication;

public class AuthenticatedUserInfo
{
    public string? UserName
    {
        get;
        set;
    }
    
    [BsonId]
    public int? UserId
    {
        get;
        set;
    }
    public string? UserAccount  
    {
        get;
        set;
    }
    
    public string? UserEmail
    {
        get;
        set;
    }
    
    public string? UserRole
    {
        get;
        set;
    }
    
    public bool IsAdmin
    {
        get;
        set;
    }
    
    public List<string>? UserPermissions
    {
        get;
        set;
    }

    /// <summary>How the account signs in (S60): the desktop reads it right after sign-in.</summary>
    public DAL.Enums.SignInMethod SignInMethod { get; set; }

    /// <summary>
    /// The account must enrol a security key and this session reaches only what enrolling needs (S60 D11): the desktop
    /// shows the forced-enrolment screen. Computed by the server on this request, not stored.
    /// </summary>
    public bool MustEnrolSecurityKey { get; set; }

    /// <summary>
    /// T496 (S66): this user holds <c>risk_administrator</c> as a direct grant, the only grant the close's governance
    /// override honours. <see cref="UserPermissions"/> merges role and direct grants, so it cannot say this. Computed by
    /// the server on this request (<c>RiskAdministratorDirectGrant</c>); false from a server that predates it.
    /// </summary>
    public bool HoldsRiskAdministratorDirectly { get; set; }
}