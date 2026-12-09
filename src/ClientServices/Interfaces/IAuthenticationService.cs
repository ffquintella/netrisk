using System;
using System.Collections.Generic;
using Model.Authentication;
using Model.FaceID;


namespace ClientServices.Interfaces;

/// <summary>
/// A service for managing the authentication of the user.
/// </summary>
public interface IAuthenticationService
{
    bool IsAuthenticated { get; set; }
    
    bool IsFaceAuthenticated { get;  }
    
    AuthenticationCredential AuthenticationCredential { get; set; }
    AuthenticatedUserInfo? AuthenticatedUserInfo { get; set; }
    
    /// <summary>
    /// Try to authenticate the user with the server.
    /// </summary>
    /// <returns></returns>
    bool TryAuthenticate();
    
    /// <summary>
    /// Try to authenticate the user with the server.
    /// </summary>
    /// <returns></returns>
    public Task<bool> TryAuthenticateAsync();
    
    /// <summary>
    /// Gets the list of authentication methods avaliable at the server.
    /// </summary>
    /// <returns> A list of authentication methods</returns>
    List<AuthenticationMethod> GetAuthenticationMethods();
    
    /// <summary>
    /// Authenticates the user with the given credentials.
    /// </summary>
    /// <param name="user"> Username</param>
    /// <param name="password"> User password</param>
    /// <returns>0 if success; -1 if unkown error; 1 if authentication error</returns>
    int DoServerAuthentication(string user, string password);


    /// <summary>
    /// Authenticates the user with the given credentials.
    /// </summary>
    /// <param name="user"></param>
    /// <param name="password"></param>
    /// <returns></returns>
    public Task<int> DoServerAuthenticationAsync(string user, string password);
    
    /// <summary>
    /// Logout the user
    /// </summary>
    void Logout();
    
    /// <summary>
    ///  Gets the information about the authenticated user from the server.
    /// </summary>
    /// <returns>0 if success; -1 if internal error; 1 if communication error;</returns>
    int GetAuthenticatedUserInfo();

    /// <summary>
    ///  Gets the information about the authenticated user from the server.
    /// </summary>
    /// <returns></returns>
    public Task<int> GetAuthenticatedUserInfoAsync();
    
    /// <summary>
    /// Checks if the auntetication token is still valid
    /// </summary>
    /// <param name="token">the value of the token</param>
    /// <param name="minutesToExpire">add times to check if it will be valid in the futre</param>
    /// <returns>true of false</returns>
    bool CheckTokenValidTime(string token, int minutesToExpire = 0);


    /// <summary>
    /// Checks if the SAML authentication process is successful
    /// </summary>
    /// <param name="requestId"></param>
    /// <returns>true if ok; false if not</returns>
    bool CheckSamlAuthentication(string requestId);
    
    /// <summary>
    /// Checks if the SAML authentication process is successful
    /// </summary>
    /// <param name="requestId"></param>
    /// <returns></returns>
    public Task<bool> CheckSamlAuthenticationAsync(string requestId);

    /// <summary>
    /// Asks the server to mint the identifier for a SAML sign-in, returning null if it refuses.
    ///
    /// Track 7 finding NR-2026-001: the client must not invent this value. See
    /// <c>AuthenticationRestService.CreateSamlRequestIdAsync</c>.
    /// </summary>
    public Task<string?> CreateSamlRequestIdAsync();

    /// <summary>
    /// <c>POST /Authentication/key/signin</c> (S60, T439): starts a usernameless key sign-in with a PKCE challenge and
    /// the loopback redirect. Null when the server refused or could not be reached.
    /// </summary>
    public Task<Model.Authentication.SecurityKeys.KeySignInStartResponse?> StartSecurityKeySignInAsync(
        string codeChallenge, string redirectUri, CancellationToken cancellationToken = default);

    /// <summary>
    /// T495: <c>POST /Authentication/key/signin</c> with the ticket a SAML sign-in answered with: the key ceremony is bound
    /// to the SAML-authenticated account. Null when the server refused or could not be reached.
    /// </summary>
    public Task<Model.Authentication.SecurityKeys.KeySignInStartResponse?> StartSecurityKeySecondFactorAsync(
        string codeChallenge, string redirectUri, string secondFactorTicket, CancellationToken cancellationToken = default);

    /// <summary>
    /// T495: one anonymous poll of <c>/Authentication/AppSAMLToken</c>. A session is stored on <c>SignedIn</c> (the
    /// caller announces it); a ticket comes back on <c>SecondFactorRequired</c>. Nothing is announced here.
    /// </summary>
    public Task<SamlSignInPoll> PollSamlSignInAsync(string requestId, CancellationToken cancellationToken = default);

    /// <summary>
    /// <c>POST /Authentication/key/token</c>: exchanges the code the loopback received, with its verifier and the same
    /// redirect URI, for a session. 0 signed in, 1 refused, -1 any other failure.
    /// </summary>
    public Task<int> CompleteSecurityKeySignInAsync(string code, string codeVerifier, string redirectUri,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// <c>POST /Authentication/key/enrolment-code</c>: an administrator's enrolment code for a session that can only
    /// register a key. 0 signed in, 1 refused, -1 any other failure.
    /// </summary>
    public Task<int> SignInWithEnrolmentCodeAsync(string login, string code, CancellationToken cancellationToken = default);

    /// <summary>Revokes this session on the server (<c>POST /Sessions/Logout</c>), then drops it locally either way.</summary>
    public Task SignOutAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Refreshes the authentication token
    /// </summary>
    /// <returns></returns>
    int RefreshToken();


    /// <summary>
    /// Discards the authentication token
    /// </summary>
    void DiscardAuthenticationToken();

    /// <summary>
    /// Notifies the authentication service that the authentication has succeeded.
    /// </summary>
    public void NotifyAuthenticationSucceeded();


    /// <summary>
    /// Registers a face authentication token asynchronously for user authentication.
    /// </summary>
    /// <param name="token">The face authentication token to be registered.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    public Task RegisterFaceAuthenticationTokenAsync(FaceToken token);

    /// <summary>
    /// Retrieves the face authentication token associated with the user.
    /// </summary>
    /// <returns>A face token object containing authentication information.</returns>
    public FaceToken? GetFaceToken();

    event EventHandler? AuthenticationSucceeded;

    /// <summary>
    /// Raised when a previously-authenticated session is discarded because the server rejected the
    /// token — e.g. it expired while the machine was asleep. Not raised by an explicit
    /// <see cref="Logout"/>, which exits the app rather than needing an in-place recovery.
    /// </summary>
    event EventHandler? SessionExpired;
}