using System;

namespace API.Security;

/// <summary>
/// Replaces the API's data-only Content-Security-Policy for one action that serves a page (S60 T433, the ceremony page).
/// Read by <c>SecurityHeadersMiddleware</c> as it writes the headers, so the middleware stays the only writer and a policy
/// set inside the action cannot be overwritten below it.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, Inherited = false)]
public sealed class PageContentSecurityPolicyAttribute(string policy) : Attribute
{
    public string Policy { get; } = policy;
}
