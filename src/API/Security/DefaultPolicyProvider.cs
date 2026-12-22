using Microsoft.AspNetCore.Authorization;

namespace API.Security;

public class DefaultPolicyProvider: IAuthorizationPolicyProvider
{
    IConfiguration Configuration { get; }
    public DefaultPolicyProvider(IConfiguration configuration)
    {
        Configuration = configuration;
    }

    public Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        throw new NotImplementedException();
    }

    public Task<AuthorizationPolicy> GetDefaultPolicyAsync()
    {
        var policy = new AuthorizationPolicyBuilder();
        if(Configuration["Saml2:Enabled"] == "True")
            policy.AddAuthenticationSchemes("headerSelector", "BasicAuthentication", "Bearer", "saml2.cookies", "saml2");
        else policy.AddAuthenticationSchemes("headerSelector", "BasicAuthentication", "Bearer");
        //policy.AddAuthenticationSchemes("headerSelector", "BasicAuthentication", "Bearer", "saml2.cookies", "saml2");
        policy.RequireAuthenticatedUser();
        policy.Requirements.Add(new ValidUserRequirement());
        // Stage 9.9 (S50 §4.7): the default and fallback policies carry the third line's read-only rule too.
        policy.Requirements.Add(ThirdLineReadOnlyRequirement.Instance);
        // T406 (S57): a plugins:sync-only token is confined to the sync actions on the default and fallback policies too.
        policy.Requirements.Add(PluginsSyncTokenConfinementRequirement.Instance);
        // T585 (S77 D4): every API token is confined to the actions declaring one of its scopes on these policies too.
        policy.Requirements.Add(ApiTokenScopeConfinementRequirement.Instance);
        // T438 (S60 D11): an account that must enrol a security key is confined on the default and fallback policies too.
        policy.Requirements.Add(SecurityKeyEnrolmentOnlyRequirement.Instance);
        // T495: likewise, so the SAML browser cookie of an account whose sign-in asks for a key reaches only the SAML approval.
        policy.Requirements.Add(FederatedBrowserSessionRequirement.Instance);
        return Task.FromResult(policy.Build())!;
    }

    public Task<AuthorizationPolicy?> GetFallbackPolicyAsync()
    {
        return GetDefaultPolicyAsync()!;
    }
}