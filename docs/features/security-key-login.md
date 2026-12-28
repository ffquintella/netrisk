# Security-key sign-in (FIDO2 / YubiKey) in place of the password

> Spec S60 · Milestone M70 · Tasks T431–T446 · Database version 121
>
> Status: **built, not yet observed with a physical key** (T433 and T445's human gates are open). The
> sections below describe the design; "Delivered differently" lists where the build departs from it.
> Every statement about code names the file or test that establishes it.
>
> Since T446 the **desktop runs both ceremonies itself**, over CTAP2/USB HID, with no system browser:
> see [Native desktop ceremony (T446)](#native-desktop-ceremony-t446). The ceremony page, the loopback
> redirect and D4/D5 below now concern the risk portal only.

## What

A user signs in to NetRisk with a FIDO2 security key (the reference device is a YubiKey 5) instead of a
password. The key is unlocked by its own PIN or fingerprint, so one gesture is two factors: something
the user has and something the user knows or is.

Registering a key **replaces** the password. From that moment the account has no usable password, and
every path that accepts one refuses it.

There are three ways an account gets a key:

| Path | Who acts | When |
|---|---|---|
| Self-service | The user, from their own profile | Any time, while signed in |
| On behalf | An administrator, with the user's key in hand | Provisioning a key before handing it over |
| Forced | An administrator sets "require a security key at next sign-in" | From that moment the account can do nothing but register a key |

## Why

- A password can be phished, guessed and reused. A FIDO2 credential is bound to the origin it was
  registered on, and its private key never leaves the device.
- The corporate security norm asks for a second factor on every sensitive operation (NRM §5.3.1) and ranks
  WebAuthn/FIDO2 first among second factors (G-002 §6.3). A key with user verification meets that in
  one step.
- The corporate password policy (rotation every six months, 15 characters when the password is the only
  factor) stops applying to an account that has no password.

## What exists today

`T70` delivered WebAuthn enrolment and assertion verification. It did **not** deliver a sign-in.

| Fact | Established by |
|---|---|
| Password sign-in is HTTP Basic, accepted on every endpoint; `GET /Authentication/GetToken` then issues a JWT, and a client renews that JWT with the same call under its bearer token | `API/Security/BasicAuthenticationHandler.cs`, `AuthenticationController.GetToken`, `ClientServices/Services/AuthenticationRestService.cs` |
| The JWT carries a name and a `jti`. On every request the handler rebuilds the principal from the database and keeps nothing else from the token | `AuthenticationController.GenerateToken`, `API/Security/JwtAuthenticationHandler.cs` |
| A session is revoked by its `jti`, or when it was issued more than 30 seconds before `user.last_password_change_date` | `JwtAuthenticationHandler.cs` (`PasswordChangeToleranceSeconds`) |
| `POST /WebAuthn/assert/complete` is anonymous and returns `{Success, UserId}`. It issues no token and no session | `API/Controllers/WebAuthnController.cs` |
| Nothing reads `FederatedSignInResult.RequiresSecondFactor`, so `authentication:requireHardwareFactorForAdmins` enforces nothing | `ServerServices/Auth/IdentityProvidersService.cs` (only writer) |
| The desktop, the website and the risk portal contain no WebAuthn code | no match for `webauthn`, `fido` or `passkey` under `src/GUIClient`, `src/WebSite`, `src/RiskPortal` |
| Registration asks for user verification and a discoverable credential as `Preferred`, not `Required` | `ServerServices/Auth/WebAuthnService.cs` |
| Ceremonies are held in memory, single-use, five minutes | `WebAuthnService.Ceremonies` |
| Registration, assertion and revocation write no security event; sign-in is recorded only through `ILogger` | `WebAuthnService.cs`, `UsersService.RegisterLoginAsync` |
| `user.change_password` is written as 0 everywhere and read nowhere: there is no "force at next sign-in" mechanism to reuse | `DAL/Entities/User.cs` and its writers |
| An administrator's user edit maps the whole `UserDto` onto the row and copies back only the password and salt | `UsersController.SaveUser`, `UsersService.SaveUser` |
| The generic audit trail records the old and new value of every modified property, the password hash included | `DAL/Context/AuditableContext.cs` |

Defects found while writing this spec, each given to a task rather than left as a remark:

- [enterprise-authentication.md](enterprise-authentication.md) described a hardware second factor for
  administrators and a desktop ceremony through the system browser, neither of them wired (T444). The
  first is wired by T444; the desktop ceremony was wired through the browser by T439 and replaced by the
  native ceremony of T446.
- A password change copies the previous bcrypt hash into `audit.old_values` (T434).
- `netrisk-console user changePwd` writes a password through `SaveUser` and does not move
  `last_password_change_date`, so it revokes no session (T443).

## Decisions

| # | Decision | Reason |
|---|---|---|
| D1 | The sign-in is **usernameless**: a discoverable credential, an empty `allowCredentials` list | Asking for a login first and returning that account's credential ids tells an anonymous caller which accounts exist and which have keys |
| D2 | **User verification is required**, at registration and at every sign-in. It is not configurable | Without it a stolen key is a stolen account. With it the key is two factors and the password can go |
| D3 | A sign-in credential must be **device-bound**: a backup-eligible credential is refused | A synced passkey can be restored onto a device the organisation never saw. The flag is signed by the authenticator and already stored (`is_backup_eligible`) |
| D4 | **Portal only since T446** (D12 replaces it for the desktop). The ceremony runs in the **system browser on a page the API serves**, and returns to the client as an authorization code with PKCE | WebAuthn binds a credential to a web origin. One page on one origin is the single authentication point for the browser clients (NRM §5.3.1) |
| D5 | **Portal only since T446** (D14 replaces it for the desktop). The code returns over a **redirect**, never by polling a request id | See "Threat model", case 1. Polling lets whoever started the request collect the session |
| D6 | The password is **destroyed**, not flagged off: the stored value is overwritten with 32 random bytes nobody keeps, and the old value is kept out of the audit trail | A flag can be flipped back in SQL and revive an old password. Random bytes are what a federated account already holds (`IdentityProvidersService`) |
| D7 | A new key is **pending** until it has answered one assertion on the page that registered it. Only then does the account switch | A registration that worked and a sign-in that does not would lock the user out with no password to fall back on |
| D8 | There are **no long-lived recovery codes** for a key account | A code the user keeps in a drawer is a weaker password. Recovery is a second key, or an administrator's short-lived enrolment code |
| D9 | Federated (`Type = "saml"`) accounts keep their identity provider's credential; a key is only their **second factor**, asked after the SAML sign-in (revised by T495, see "SAML second factor") | The identity provider owns the credential, so a key never replaces it and never signs the account in alone. Originally out of scope; the product owner asked for the key as an additional verification after SSO |
| D10 | Any FIDO2 authenticator that meets D2 and D3 is accepted by default. **YubiKey-only is an opt-in policy** | Restricting by model needs verified attestation and the FIDO metadata; a deployment that has not set that up must still be able to enrol |
| D11 | "Must enrol" is a property of the **account**, evaluated on every request. It is not a claim in a token | The handler keeps nothing from the token but the name, a client renews tokens with a bearer call, and Basic is accepted everywhere. A claim would be bypassed by all three |

Decisions D12 to D17 were added by T446; see [Native desktop ceremony (T446)](#native-desktop-ceremony-t446).

D3 does not make "hardware key only" true by itself. Whether the authenticator is a roaming key or
built into the computer is a hint from the browser, not part of what the authenticator signs, so a
platform authenticator that does not sync passes D3. Only the model allow-list (D10) excludes it.

## Account states

Both columns are on the `user` table (the table keeps its legacy singular name; the new columns follow
[the Track 6 convention](../plano-uniformizacao-banco.md)).

`user.sign_in_method` is an `int` with a C# enum and an explicit conversion.

| Value | Meaning | Basic / password | Key sign-in |
|---|---|---|---|
| `Password` (0, default) | Today's behaviour | accepted | refused |
| `SecurityKey` (1) | The key replaced the password | refused | accepted |

`user.security_key_enrolment_required` (`tinyint(1)`) is set by an administrator or by issuing an
enrolment code, and cleared when a key is confirmed.

An account **must enrol** when any of these holds:

- the stored flag is set;
- the account is an administrator in `Password`, and `authentication:requireHardwareFactorForAdmins`
  is on. This is computed, not stored, so turning the setting off releases the administrators at once;
- the account is in `SecurityKey` and has no confirmed, unrevoked key.

```
Password ──register, key confirmed──▶ SecurityKey
Password, must enrol ──password sign-in──▶ enrolment-only ──register, key confirmed──▶ SecurityKey
new account, no password ──enrolment code──▶ enrolment-only ──register, key confirmed──▶ SecurityKey
SecurityKey, last key lost ──enrolment code──▶ enrolment-only ──register, key confirmed──▶ SecurityKey
SecurityKey ──administrator "return to password"──▶ Password (keys revoked, password-reset link sent)
```

Both columns, and `last_password_change_date`, are written only by the operations in this document.
The two user-edit routes (`PUT /Users/{id}`, `PUT /Users/{id}/with-permissions`) must leave all three
untouched whatever the request body holds. Today they would reset a column the DTO does not carry,
which would return a key account to `Password` with a destroyed password.

## Sign-in

```
POST /Authentication/key/signin            anonymous   { codeChallenge, redirectUri }
        → { requestId, ceremonyUrl, expiresInSeconds }
GET  /Authentication/key/page              anonymous   the ceremony page, served by a controller action
POST /Authentication/key/signin/options    anonymous   { requestId }            → assertion options
POST /Authentication/key/signin/assert     anonymous   { requestId, assertion } → { redirectTo }
POST /Authentication/key/token             anonymous   { code, codeVerifier }   → the JWT
```

1. The client creates a random verifier, sends its SHA-256 as `codeChallenge`, and names where the
   code must come back to.
2. The client opens `ceremonyUrl` in the system browser. The page asks the key for an assertion with
   an empty `allowCredentials` list and `userVerification: required`.
3. The server verifies the assertion, finds the account from the credential, and runs the **sign-in
   gate** (below). On success it mints a single-use code, valid for 60 seconds, bound to the request's
   `codeChallenge` and `redirectUri`, and tells the page to go to `redirectUri?code=…`.
4. The client exchanges the code and its verifier for the JWT. This call is the one the client itself
   makes, so the approved-client check (`ClientRegistration`) runs here.

`redirectUri` is accepted only when it is `http://127.0.0.1:{port}/…` or an entry of
`app:allowedRedirectUris`. Anything else is a 400 before a ceremony starts.

**The sign-in gate.** Password and key sign-in must apply the same account checks, and today they
live inline in `BasicAuthenticationHandler`. They move into one service that the Basic handler, the
JWT handler and the key sign-in all call: the attempt throttle, `Lockout`, `Enabled`, the sign-in
method, and whether the account must enrol. A check added to one path and not the other is the
failure this prevents; T312's note records exactly that drift in the API-token handler.

**Throttling.** A usernameless sign-in has no account until the assertion is verified, so only the
per-address budget of `ILoginAttemptTracker` can be checked first. The per-account counter applies
from the moment the credential names an account.

**Failures.** Every refusal the page shows is the same sentence, whatever the cause (unknown
credential, pending or revoked key, disabled account, wrong method). The cause goes to the event log.
A signature counter that does not advance stays a refusal and is recorded as a possible cloned key;
the implementation must confirm whether Fido2 4.3.3 raises that itself before NetRisk's own check
runs, and record the event either way.

## Registering a key

Registration for sign-in asks for `userVerification: required`, `residentKey: required` and
`authenticatorAttachment: cross-platform`. The server refuses a response whose user-verified flag is
clear or whose credential is backup-eligible (D2, D3).

The new credential is stored **pending** (`confirmed_at` is null). The page then asks that key for
one assertion, inside the same ticket. This assertion mints no code and no session: it only proves
the key can sign in. On success the server confirms the key. On failure, or when the ticket expires,
the pending row is deleted, so the same key can be registered again. A pending key can never sign in.

Confirming the **first** key of a `Password` account switches it, in one transaction:

- `sign_in_method = SecurityKey`;
- the password overwritten (D6), with the `Password` property excluded from the generic audit trail;
- the enrolment flag cleared;
- `last_password_change_date` set, which revokes every session issued more than 30 seconds earlier,
  and the session that asked for the ticket revoked by its `jti`, which closes the 30-second window;
- the event rows written, and the user notified by e-mail.

The user then signs in with the key. That first real sign-in is the visible proof the switch worked.

A browser page has no NetRisk session, so it is given a **ticket**:

```
POST /WebAuthn/enrolment-tickets           { userId?, currentPassword? } → { url, expiresInSeconds }
```

A ticket is random, single-use, valid for five minutes, kept in memory as its hash, and travels in
the URL fragment so it reaches neither a server log nor a `Referer` header. It names the account the
key will belong to and who asked for it. The page shows that account's name before the key is
touched.

Creating a credential is a sensitive operation (NRM §5.3.1), so a live session alone is not enough:

| Who asks | For which account | Proof required |
|---|---|---|
| A `Password` user | their own | the current password, in the ticket request |
| A `SecurityKey` user (adding a second key) | their own | the page first asks one of their existing keys for an assertion |
| An administrator in `Password` | another | the administrator's current password, in the ticket request |
| An administrator in `SecurityKey` | another | the page first asks the administrator's own key for an assertion |
| An account that must enrol | its own | none: enrolling is all it can do |

With `authentication:securityKey:enrolmentProof = code`, an account in `Password` also needs a valid
enrolment code to get a ticket for itself. See threat case 8.

### On behalf of a user

An administrator opens the user in Administration > Users, chooses **Register a key for this user**,
plugs in the user's key and completes the page. The credential row records `registered_by_id`. The
user receives a notification naming the administrator and the key, and the key appears in the user's
own list marked "registered by …". No session for the user is created at any point.

User verification is required, so the key must have a PIN before it can be registered. The
administrator sets a temporary one and the user changes it on receipt. NetRisk cannot enforce that
change: WebAuthn gives a relying party no control over the PIN. The operator guide (T445) says so and
describes the Yubico tooling that can.

### Forced at next sign-in

An administrator ticks **Require a security key at next sign-in** on the user. Since T495 the flag
applies to a federated account too: its SAML session is then enrolment-only until a key is confirmed.

From the next request on, the account must enrol (D11). Any principal built for it, from a JWT or
from Basic, is marked **enrolment-only**, and a requirement added to every authorization policy
refuses that mark, in the way the third-line requirement already refuses writes. The exceptions are
the routes enrolment needs: the ticket, the caller's own key list, token renewal and sign-out. A
session that was already open is restricted on its next request, not at its next sign-in.

The desktop reads the state from the sign-in response and shows one screen, "Register your security
key". The restriction is the server's, not the screen's: an inventory test proves it for every action.

API tokens are **not** restricted by the flag. A token is a separate credential that pipelines depend
on, and the flag is about how a person signs in. An administrator who wants to cut all access disables
the account.

### An enrolment code, when there is no way in

A new account that should never have a password, and a key account whose only key is lost, cannot
sign in to enrol. An administrator issues an **enrolment code**:

```
POST /Users/{id}/security-key/enrolment-code      RequireAdminOnly → the code, shown once
POST /Authentication/key/enrolment-code           anonymous  { login, code } → a JWT
```

Issuing a code sets the account's enrolment flag, so the JWT the code buys is enrolment-only by D11.
The code never signs anybody in: it only opens the session that can register a key, and that session
is revoked by its `jti` when the key is confirmed.

The code is 20 base32 characters (100 bits) from `Tools.RandomGenerator`, stored only as
`HashTool.CreateSha256`, single-use, valid for 60 minutes by default and 24 hours at most. It is a
`links` row of a new type, like a password-reset link (NR-2026-014). `LinksService` generates its own
longer keys, so the typed code needs a generator of its own. The new type is **never added to
`SyncLinkTypes.Pushed`**, so it never reaches the website; a test asserts that. Redeeming a code is
throttled per address and per account, compares in fixed time, and answers one sentence for every
failure. Issuing one writes an event and notifies the user.

## Managing keys

| Action | Who | Rule |
|---|---|---|
| List own keys | the user | name, model, registered on, registered by, last used |
| Rename | the user | |
| Remove own key | the user | refused for the last confirmed key of a `SecurityKey` account |
| Revoke a user's key | `RequireAdminOnly` | the row is kept; revoking the last key leaves the account unable to sign in until a code is issued, and the dialog says so |
| Return to password | `RequireAdminOnly` | revokes every key, sets `Password`, sends a password-reset link; refused for an administrator while the hardware policy is on |

Removing or revoking a key, and returning to password, set `last_password_change_date`. Without that
a session opened with a stolen key would outlive the key's revocation, because a client can renew its
token indefinitely.

The desktop warns a user who has exactly one key, on the profile screen and once after sign-in. A
second key is the recovery plan.

**Break-glass.** Today "local administrator login always remains available" is the guard against a
lockout. A key account has no password, so the guard becomes a new operation of the existing console
command, `netrisk-console user resetSignIn`, beside `add`, `remove`, `changePwd` and `list`. It
revokes the account's keys and prints an enrolment code. It needs the database credentials the
console already needs, and writes an event with the actor `console`.

## What stops accepting a password

For an account in `SecurityKey`:

| Surface | Behaviour |
|---|---|
| HTTP Basic (desktop, console client, scripts) | 401, same body as a wrong password, answered after the same bcrypt comparison so the timing does not reveal which accounts use keys |
| Risk portal sign-in form | the same refusal; the page offers "Sign in with a security key" |
| Any password write: the self-service route, the website's reset, the sync that applies it, `user changePwd` | refused inside `UsersService.ChangePassword`, the one method they all reach; `user changePwd` is moved onto it |
| Website password reset | no link is issued for the account |
| API tokens | unchanged. A token is its own credential, issued and revoked on its own |

Scripts that used Basic with a personal password must move to an API token before the account
switches. The switch dialog says this.

## Clients

**Desktop.** `LoginWindow` gains **Sign in with a security key** and **I have an enrolment code**. Since
T446 the key path runs the ceremony in the desktop process with an in-app dialog (PIN, touch, key swap,
errors); the loopback listener and the browser launch are gone. `UserInfo` gains a **Security keys** section.
`UsersView` gains the user's key list, **Register a key for this user**, **Require a security key at
next sign-in**, **Issue an enrolment code**, **Revoke** and **Return to password**. All of it follows
[the UI standard](../ui-standard.md): strings in the three `.resx` files, classed buttons, no inline
colour.

**Ceremony page.** The API has no static-file middleware, and the authorization inventory covers
controller actions only. So the page and its one script are served by controller actions, which puts
them under `ControllerAuthorizationInventoryTest` and on its allowlist with a reason. No inline
script, a strict `Content-Security-Policy`, `frame-ancestors 'none'`, no third-party resource.

**Risk portal.** The portal is another client of the same flow. Its sign-in page sends the browser to
the ceremony page with a redirect back to the portal (an `app:allowedRedirectUris` entry) and keeps
the verifier in its own server-side session.

**The relying-party id** is the host the ceremony page is served from
(`authentication:webauthn:relyingPartyId`, else the host of `app:baseUrl`). It is fixed at first
registration: changing the API's host name afterwards orphans every registered key. The operator
guide states this before anything else.

## Authenticator policy (YubiKey-only)

| Key | Default | Meaning |
|---|---|---|
| `authentication:securityKey:enabled` | `true` | Off hides the feature and refuses new registrations; existing key accounts keep signing in |
| `authentication:securityKey:deviceBoundOnly` | `true` | D3 |
| `authentication:securityKey:allowedAaguids` | empty | A comma-separated list of authenticator model ids. Empty accepts any model |
| `authentication:securityKey:metadataPath` | empty | A FIDO metadata (MDS3) blob on disk, for deployments with no outbound access |
| `authentication:securityKey:enrolmentProof` | `password` | `code` makes a `Password` account present an enrolment code to register its first key |
| `authentication:securityKey:enrolmentCodeMinutes` | `60` | 5 to 1440 |
| `authentication:requireHardwareFactorForAdmins` | existing | Now means: every administrator in `Password` must enrol |

An AAGUID is only trustworthy when the attestation that carries it is verified. So a non-empty
`allowedAaguids` requires `authentication:webauthn:attestation = direct` and attestation verified
against the metadata; the API refuses to start on the inconsistent combination instead of enforcing a
list anyone can spoof. Yubico publishes the AAGUID of each YubiKey model; the operator guide links the
list rather than copying it.

Device facts the design leans on, to be re-checked against Yubico's documentation at implementation:
a YubiKey 5 holds 25 discoverable credentials (100 from firmware 5.7), eight wrong PINs in a row lock
the FIDO application until it is reset, and a reset erases every credential on the key. A U2F-only key
cannot be used: it has neither user verification nor discoverable credentials.

## Schema (database version 121)

`Structure/121.sql` is guarded statement by statement; `Data/121.sql` holds the history insert and
the version bump.

| Table | Change |
|---|---|
| `user` | `sign_in_method int NOT NULL DEFAULT 0`, `security_key_enrolment_required tinyint(1) NOT NULL DEFAULT 0` |
| `webauthn_credentials` | `confirmed_at DATETIME NULL`, `transports varchar(100) NULL`, `registered_by_id int NULL` + `fk_webauthn_credentials_registered_by_id` |
| `security_key_events` (new, insert-only) | `id`, `created_at`, `event_type int`, `user_id` + `fk_security_key_events_user_id`, `actor_user_id NULL` + `fk_security_key_events_actor_user_id`, `actor varchar(64)` (a login, `console` or `system`, kept when the actor has no user row), `credential_id NULL` + `fk_security_key_events_credential_id`, `client_address varchar(64) NULL`, `detail varchar(500) NULL`; `idx_security_key_events_user_id_created_at` |

A credential registered before this version has no `confirmed_at` and cannot sign in. It must be
registered again. No client ever called the T70 endpoints, so production is expected to hold none;
T431 counts the rows in production before the version ships and records the number in its note.

Event types: key registered (pending), key confirmed, key registered on behalf, key renamed, key
revoked, sign-in succeeded, sign-in refused, possible clone, method changed, enrolment required set
or cleared, enrolment code issued, enrolment code redeemed, enrolment code refused, console reset.

## Threat model

| # | Case | Answer |
|---|---|---|
| 1 | An attacker starts a sign-in and sends the victim the genuine ceremony link. The victim touches their key; the attacker collects the session | The code goes to the victim's own loopback address or to a pre-registered redirect, never to whoever holds the request id. The attacker holds a verifier and never sees a code |
| 2 | A program on the victim's machine listens on loopback and captures the code | It has no verifier. With case 1's attacker cooperating it has both: malware already running as the user is outside what this feature defends, and is recorded as residual |
| 3 | An anonymous caller learns which logins exist or have keys | D1: no login is ever submitted to the key sign-in. Basic answers a key account like a wrong password, in the same time. Code redemption answers one sentence |
| 4 | A stolen key | Useless without the PIN or fingerprint (D2); eight wrong PINs lock it. Revoking it ends the sessions it opened |
| 5 | A synced passkey restored on an unknown device | Refused at registration (D3) |
| 6 | A phishing site relays the ceremony | The browser signs the real origin into the assertion; the server refuses any origin not in `authentication:webauthn:origins`. For the desktop, which writes the origin itself since T446, see native cases 17 and 23 |
| 7 | An administrator registers their own key on a user's account and signs in as that user | Not prevented: an administrator can already reset a password. It is recorded (`registered_by_id`, an event) and the user is notified and sees the key in their list |
| 8 | An attacker who holds a stolen password registers **their** key. The real password is destroyed and the owner is locked out | The owner is e-mailed at the switch, and an administrator's revoke plus enrolment code undoes it. `enrolmentProof = code` closes it: the password alone no longer registers a key |
| 9 | A leaked enrolment ticket or code | Single-use, minutes long, hashed at rest, throttled; a ticket travels in the URL fragment; use and issue are events and notifications |
| 10 | The old password is revived | It no longer exists, in the row or in the audit trail (D6); every password write is refused |
| 11 | An account that must enrol reads data, through a JWT, a renewed JWT or Basic | D11: the restriction is rebuilt from the account on every request; proven by inventory, not by review |
| 12 | An administrator's ordinary user edit changes the sign-in method or clears the flag | The edit routes preserve the three columns; a test sends a body that tries |
| 13 | The last administrator loses their only key | Console break-glass on the host |
| 14 | The sign-in checks drift between password and key | One sign-in gate; a test runs every account state through every path |
| 15 | A cloned key | A counter that does not advance is refused and recorded |

**Residual risk.** Pending sign-ins, tickets and ceremonies are in memory, as ceremonies already are:
a restart cancels the ones in flight, and a multi-instance deployment must pin the browser round trip
to one instance. Cases 2 and 7 are accepted as described, and case 8 is only detected, not prevented,
under the default `enrolmentProof`. The event table is insert-only by convention, like
`permission_grant_events`; enforcing that with a database restriction on a separate instance
(NRM §5.3.1) is an existing gap this milestone does not close.

## Tests that establish the claims

| Claim | Test (to be written with the task) |
|---|---|
| A key account refuses Basic and every password write | `SecurityKeyPasswordSurfacesTest` (API.Tests), `UsersServiceTest` additions |
| Password, JWT and key paths apply the same gate | `SignInGateParityTest`: every account state through every path |
| The code is single-use, bound to verifier and redirect, 60 seconds | `KeySignInCodeFlowTest` |
| A non-loopback, unlisted redirect is refused | `KeySignInRedirectPolicyTest` |
| Registration refuses an unverified or backup-eligible credential | `WebAuthnServiceInMemoryTest` additions |
| A pending key cannot sign in, is deleted on failure, and can be registered again | `SecurityKeyPendingTest` |
| The switch destroys the password and leaves no hash in `audit` | `SecurityKeySwitchTest` |
| The switch, a revoke and a return to password end older sessions | `SecurityKeySessionRevocationTest` |
| An account that must enrol reaches nothing else, by JWT, renewed JWT or Basic | `EnrolmentOnlyInventoryTest`: every API action through its real policy |
| A user edit cannot change the method, the flag or the revocation date | `UserEditPreservesSignInStateTest` |
| The last key cannot be removed by its owner | `SecurityKeyManagementTest` |
| The enrolment code is single-use, expiring, throttled, uniform in failure and never synced | `EnrolmentCodeTest`, `SyncLinkTypesTest` addition |
| Every lifecycle step writes its event | asserted in each of the above |
| The new anonymous routes are on the allowlist with a reason | `ControllerAuthorizationInventoryTest` |
| Version 121 applies twice and matches a clean pass | `SchemaUpgradeIdempotenceTest`, `SchemaUpgradeRetryTests` |
| T446: the native ceremony's claims | the tables in [Native desktop ceremony (T446)](#native-desktop-ceremony-t446) |

The ceremony itself cannot be unit-tested end to end: it needs a browser (portal) or the CTAP2 device
(desktop) and an authenticator. T433 is ticked only after both ceremonies are **observed** with a
physical YubiKey, and the desktop's native ceremonies have an observation task of their own (T539); a browser's virtual
authenticator may add repeatable coverage but does not replace that. Desktop UI tests are updated to
compile and are not run (S54 §3).

## Corporate security norm

This feature does not change the data handled, so the product's classification stands. Items that
need a human decision and are not presumed here:

| Item | Gate |
|---|---|
| Changing a basic security component (the sign-in) | security-team approval before production |
| Own authentication instead of federation to the corporate directory | Already the product's position for local accounts; the security team's standing justification must cover the new method |
| Session length for a key session (G-002 §6.3: re-authentication in 12 hours, 15 minutes idle for administrative functions) | Security team. This milestone does not change the JWT lifetime or the bearer renewal |
| Progressive lockout (3 errors → 1 minute, +2 → 15 minutes, +2 → 1 hour, by address first) | `LoginAttemptTracker` allows four free failures and backs off from 5 seconds to 15 minutes. The new paths inherit it. Bringing it to the norm is separate work for the security team to prioritise |
| Audit trail on a separate instance with a database-enforced insert-only rule | Existing gap, see residual risk |
| Whether a password alone may register a first key (`enrolmentProof`), and whether an administrator on a password may register keys for others | Recommended: `code`, and `requireHardwareFactorForAdmins` on. The the security team's call |
| T446 moved origin binding into the desktop, types the key's PIN into NetRisk and needs an elevated NetRisk on Windows (native cases 23 to 26) | security-team review before the native ceremony reaches production; the `webauthn.dll` follow-up removes the elevation |

Each release that ships part of this milestone carries the change document the norm requires
(`documento-de-mudanca`), produced in T445.

## SAML second factor (T495)

A SAML account that holds a confirmed, unrevoked key gets **no session** from its identity provider's
sign-in alone. The key is an additional verification after SSO, not a replacement for the credential
the identity provider holds.

1. The desktop runs the SAML sign-in as before (minted request id, browser approval naming the
   machine, NR-2026-001). `GET /Authentication/AppSAMLToken` then answers **202** with a
   `FederatedSecondFactorChallenge` instead of a JWT when `ISignInGate.RequiresSecondFactorAsync`
   holds. The SAML request is spent by that answer.
2. The ticket is 256 random bits, kept only as its SHA-256, **single use** (any presentation spends
   it, a bad challenge or redirect included), valid **2 minutes**, bound to the account and to the
   client registration that minted the SAML request.
3. The desktop starts its key ceremony with the ticket: since T446 the native one
   (`POST /Authentication/key/native/signin`, `SecondFactorTicket`), which spends the ticket and refuses
   it unless the starting `ClientId` is the one the ticket was issued to. The request is **bound**: its options
   list only that account's keys (a proof ceremony, user verification required), an assertion by any
   other account's key is refused and counted against the bound account, and re-asking for options is
   counted with the assertions (three).
4. The code is minted on the gate path `FederatedSecondFactor`, which only a federated account takes,
   and `POST /Authentication/key/token` exchanges it only for the same client registration. The
   exchange re-asks the gate and re-checks that the key is live. The success event carries
   "second factor after the identity provider's sign-in".

Where the pending state lives: in memory, in `KeySignInStore`, like the key sign-in's own requests
and codes (no schema change). A restart cancels a SAML sign-in that waits for its key; the user signs
in again. Rejected alternative: running the assertion on the browser's approval page. It needs one
browser trip less, but the key would then answer in whatever browser the approval link was opened in,
so a consent-phished victim's touch would hand the session to the attacker's desktop. With the code
flow the key answers for the machine holding the PKCE verifier and the loopback listener (D4, D5).

**The SAML browser cookie is confined.** Every policy also accepts the `saml2.cookies` cookie, and
`GET /Authentication/GetToken` mints a JWT for whatever principal reaches it, so without more the
browser that only passed the identity provider could mint its own session. The cookie's
`OnValidatePrincipal` (`FederatedBrowserSession`) marks the principal from the live row when the
account holds a key or must enrol, or when the name resolves to a **local** account (a SAML assertion
never authenticates one; otherwise a colliding NameID would reach a key-protected local account), and
`FederatedBrowserSessionRequirement`, on every policy, confines a marked principal to the actions
declared `[AllowedBeforeFederatedSecondFactor]`: `SAMLSingIn` and `SAMLApprove`. It fails closed.

The rules for a federated account:

| Operation | Federated account |
|---|---|
| Usernameless key sign-in | Refused by the gate (`WrongMethod`), whatever the row's method |
| Administrator registers a key on its behalf | Allowed, with the administrator's own proof |
| Its own ticket, with a confirmed key | Allowed; the proof is that key |
| Its own ticket, no key, not required to enrol | Refused (422): the identity provider's sign-in alone is what a phished credential gives |
| Its own ticket in the enrolment-only session the flag opens | Allowed with `enrolmentProof = password`; with `code` it needs a code, and none can be issued, so an administrator registers it |
| Require a key at next sign-in | Allowed; the administrators' hardware policy does **not** reach it (it is about replacing a password) |
| Confirming its first key | No switch, the password bytes are untouched, every session ends (`SessionCutoff.EndingEverySessionAt`) |
| Remove its own last key | Refused (`security_key_last_key`); an administrator revokes it |
| Revoke a key | Allowed; every session ends |
| Return to password, enrolment code, console `resetSignIn` | Refused (422 `security_key_federated_account`) |

| Claim | Test |
|---|---|
| A SAML sign-in of an account with a key yields a ticket, not a session; the request is spent | `SamlSignInFlowTest` (API.Tests) |
| Only the bound account's keys answer; a replayed or unverified assertion is refused | `SamlSecondFactorTest` (ServerServices.Tests) |
| The ticket is single-use, short-lived, unknown tickets start nothing | `SamlSecondFactorTest` |
| The code goes only to the client registration of the SAML sign-in | `SamlSecondFactorTest`, `SecurityKeyCeremonyControllerTest` |
| A federated account's key never signs in alone | `SamlSecondFactorTest`, `SignInGateParityTest` |
| The SAML browser cookie reaches only the approval, GetToken included | `FederatedBrowserSessionInventoryTest` |

Each claim above was observed failing with its rule removed. Not observed: the flow with a real
identity provider, browser and key.

## Native desktop ceremony (T446)

The desktop no longer opens a browser for a security key. It speaks CTAP2 to the key over USB HID in
its own process, shows its own dialog for the PIN, the touch and the errors, and builds the WebAuthn
messages a browser would have built. The server-side verification is unchanged code: Fido2NetLib
checks what the desktop sends exactly as it checked what the page sent
(`NativeClientMessagesFido2Test` runs the desktop's own message code through it).

### What changes, and why it needs its own threat model

In a browser, the browser writes `clientDataJSON` and the origin in it is the page's: a phishing site
cannot obtain an assertion that names NetRisk's origin (threat case 6). A native client writes
`clientDataJSON` itself. The origin in it now proves only **which address an honest client connected
to**, not which software asked. Any program running as the user can speak CTAP2 to a plugged-in key and
write any origin. The controls below rebuild what the browser gave for the honest client, and bind the
result to the request so the native routes cannot be used as a relay; cases 23 and 24 state what no
control here can stop.

### Decisions

| # | Decision | Reason |
|---|---|---|
| D12 | The desktop runs **both ceremonies itself** (sign-in, including the SAML second factor, and enrolment). The ceremony page stays, for the risk portal only | The product owner's decision for T446: no browser round trip, one in-app dialog |
| D13 | The origin the desktop writes is the **origin of the address its REST calls go to** (`Server` in its configuration), serialized as a browser would; never one a server names. The relying-party id the server asks for must be **that host or a domain above it**, or the key is not asked; plain http only to loopback | This is the browser's rule. It is what stops a server the desktop is pointed at from making the key sign for another site's relying party (case 17) |
| D14 | A native request is **bound to the approved `ClientId` that started it and to its PKCE challenge**. The assertion and the verifier arrive together, the verifier and the `ClientId` are checked **before** the assertion is spent, the code never leaves the server, and a request takes **one** assertion | The redirect bound the page's code to the machine holding the verifier (D5). With no redirect, the verifier and the registration bind the request to the process that started it |
| D15 | Page requests and native requests **never advance each other's**, in both directions; a native enrolment ticket is advanced only through an **authenticated** route, by the account that asked for it from the session that asked, and the page refuses it. Any misuse spends the ticket | A native request id or ticket sent to a victim's browser must be useless there (case 16, which is case 1 again) |
| D16 | The desktop **refuses to run a ceremony when TLS validation is off** (`Server:AllowInvalidCertificate`) | D13 trusts the configured host only because TLS authenticates it; without that, whoever answers can relay the real server's challenge |
| D17 | The transport is **Yubico.YubiKey 1.18.2** (Apache-2.0, maintained by Yubico; Windows, macOS, Linux). It drives **YubiKeys only**, and raw FIDO HID on **Windows needs an elevated process** | See "Library" below. Rejected: libfido2 (vendor-neutral, but no maintained .NET binding on NuGet and a native library to build, ship and sign per platform) and a CTAP2-over-HID stack of our own (vendor-neutral, but a protocol implementation that cannot be verified here without hardware) |

D1, D2, D3 and D6 to D11 hold unchanged. The native sign-in options are usernameless and require user
verification (`NativeKeySignInTest.TheNativeOptionsAreUsernamelessAndRequireUserVerification`). The
desktop verifies the key's PIN before every operation and does not post an answer without the UV flag
(`NativeSecurityKeySignInTest.AnAssertionWithoutUserVerificationIsNotPosted`,
`NativeSecurityKeyEnrolmentTest.ARegistrationWithoutUserVerificationIsNotPosted`), and the server still
refuses one (`KeySignInCodeFlowTest.AnUnverifiedUserIsRefusedUniformly`). Registration goes through the
same `WebAuthnService.CompleteRegistrationAsync` (device-bound, pending until confirmed), and a native
ticket runs the confirmation stage before the account switches
(`NativeEnrolmentTicketTest.TheRequestersSessionRegistersAndConfirmsAKeyAndTheAccountSwitches`,
`NativeClientMessagesFido2Test.TheDesktopsRegistrationAndConfirmationPassFido2AndSwitchTheAccount`).
D10 narrows **on the desktop only**: the server policy still accepts any FIDO2 key, the portal still
does, and the desktop drives YubiKeys alone (D17).

### Flow

```
POST /Authentication/key/native/signin         anonymous, approved ClientId  { codeChallenge, secondFactorTicket? }
        → { requestId, optionsJson, expiresInSeconds }
POST /Authentication/key/native/signin/assert  anonymous, approved ClientId  { requestId, assertion, codeVerifier }
        → the JWT, or 401 with the uniform sentence
POST /WebAuthn/enrolment-tickets               session   { …, native: true }           → { ticket, expiresInSeconds }
POST /WebAuthn/enrolment-tickets/advance       session   { ticket, response?, name? }  → the next stage and its options
```

1. Sign-in: the desktop makes a verifier, sends its challenge (and the SAML ticket, T495), and receives
   the assertion options. It checks the relying-party id against its own host (D13), builds
   `clientDataJSON` with its own origin, asks the key (PIN, then touch), checks that the answer names
   that relying party and is user-verified, and posts the assertion with the verifier (D14).
2. Enrolment: the desktop asks for a native ticket with the proof the S60 table requires, then advances
   it stage by stage: the requester's own key proves who asks (key requesters), the user swaps to the
   new key, the new key registers, then answers one confirmation assertion. The server ends the ticket
   on any refusal and deletes the pending key.

### Threat model (native)

| # | Case | Answer | Test |
|---|---|---|---|
| 16 | A request id or a native ticket reaches a victim's browser (a link, a log) | The page refuses native requests and native tickets, and spends the ticket | `NativeKeySignInTest.ThePageCannotAdvanceANativeRequest`, `NativeEnrolmentTicketTest.ThePageRefusesANativeTicketAndSpendsIt` |
| 17 | The victim's genuine desktop is pointed at an attacker's server (a configuration change, a DNS answer) that relays the real server's options | The desktop writes the origin of the address it connects to, and refuses a relying-party id that is not that host or above it: the key is never asked. A server that rewrites the options gains nothing either: the origin the desktop writes is still its own, which the real server does not list | `NativeClientOriginTest.AnotherSitesRelyingPartyIsRefused`, `NativeSecurityKeySignInTest.AServerThatNamesAnotherSitesRelyingPartyNeverReachesTheKey`, `NativeSecurityKeyEnrolmentTest.CreationOptionsForAnotherRelyingPartyNeverReachTheKey`, `NativeKeySignInTest.AnOriginOutsideTheConfiguredListIsRefused`, `NativeClientMessagesFido2Test.AnOriginTheServerDoesNotListIsRefused` |
| 18 | TLS interception relays the challenge while the desktop believes it talks to the real host | TLS validation is what binds the configured host to the server; with it off the desktop refuses the ceremony (D16) | `NativeSecurityKeySignInTest.AnInstallationThatAcceptsInvalidCertificatesNeverStarts`, `NativeSecurityKeyEnrolmentTest.AnInstallationThatAcceptsInvalidCertificatesNeverAdvancesTheTicket` |
| 19 | Someone who observed a request id or an assertion finishes the sign-in | The finisher needs the starter's verifier and `ClientId`, checked before the assertion is spent; a request takes one assertion; no code is ever returned. The `ClientId` is an identifier, not a secret: the verifier is what only the starting process holds | `NativeKeySignInTest.AWrongVerifierIsRefusedBeforeTheAssertionIsSpentAndEndsTheRequest`, `NativeKeySignInTest.AnotherClientRegistrationCannotFinishTheRequest`, `NativeKeySignInTest.ANativeRequestTakesOneAssertion`, `NativeKeySignInTest.AVerifiedKeySignsInWithTheVerifierAndNoCodeIsLeftInFlight`, `SecurityKeyCeremonyControllerTest.OnlyAnApprovedClientMayStartOrFinishANativeSignIn` |
| 20 | A leaked native enrolment ticket is used by another signed-in account or another session | Only the requesting account, from the requesting session, may advance it; any other presenter spends it and the pending key is deleted | `NativeEnrolmentTicketTest.AnotherAccountCannotAdvanceTheTicketAndThePendingKeyIsDeleted`, `NativeEnrolmentTicketTest.AnotherSessionOfTheSameAccountCannotAdvanceTheTicket`, `SecurityKeyAdminRoutesTest.TheAdvanceRouteNamesTheCallerAndTheirSession` |
| 21 | A SAML second-factor ticket is used from another client registration | The native start spends it and refuses it unless the `ClientId` is the one it was issued to; only the bound account's keys answer | `NativeKeySignInTest.ASecondFactorTicketFromAnotherRegistrationIsRefusedAndSpent`, `NativeKeySignInTest.ASecondFactorIsAnsweredByTheBoundAccountOnly` |
| 22 | A `clientDataJSON` that claims a cross-origin frame | Refused by Fido2NetLib, which NetRisk does not configure to allow cross-origin requests | `NativeKeySignInTest.ACrossOriginClientDataIsRefused` |
| 23 | **Malware or a look-alike "NetRisk" running as the user** asks the key to sign for NetRisk's relying party with any origin it likes | **Not prevented.** Any process of the user can speak CTAP2 to a plugged-in key, and on Windows `webauthn.dll` lets any program name any relying party. What stands between it and the account is the key's PIN typed into that program and a touch, as it was when such a program could drive the browser. The server cannot tell a genuine desktop from any program holding an approved `ClientId`: there is no client attestation. Residual, like case 2 | none: stated, not testable |
| 24 | **Remote desktop.** The user works through RDP, VNC or Citrix | The desktop finds only keys plugged into the machine NetRisk runs on. Windows' WebAuthn redirection over RDP goes through `webauthn.dll`, which this transport does not use, so a key at the user's own machine is not found unless USB is redirected at device level, which also exposes the key to everything on the remote host. Nothing on screen tells the user which process on that host asked for the touch | none: a limit, stated |
| 25 | The PIN is typed into NetRisk instead of an operating-system dialog | It is handed once to the SDK as UTF-8 bytes that are zeroed after use, and never logged; the .NET string cannot be wiped and lives until collected. A keylogger on the machine sees it, as it would in a browser | `SecurityKeyPromptStateTest.ASubmittedPinIsHandedOverOnceAndTheBoxIsCleared` |
| 26 | Windows: raw FIDO HID needs an **elevated** NetRisk | The desktop refuses before touching the device and tells the user to start NetRisk as administrator. Running elevated enlarges what a compromise of the NetRisk process can do on that machine: a real cost, accepted with D17, and the reason a `webauthn.dll` backend is the first follow-up | `NativeSecurityKeySignInTest.AKeyFailureIsItsOwnOutcomeAndNothingIsPosted` (the outcome and its message); the elevation probe itself needs Windows and was not run |

### What the server checks now that no browser does

| Check | Where | Test |
|---|---|---|
| The origin in `clientDataJSON` is listed in `authentication:webauthn:origins`. **Operators must list the address desktops connect to** (their `Server` setting) | Fido2NetLib, configured by `WebAuthnService.OriginsOf` | `NativeKeySignInTest.AnOriginOutsideTheConfiguredListIsRefused` |
| `crossOrigin` refused; challenge, type, relying-party hash, UV and signature as before | Fido2NetLib | `NativeKeySignInTest.ACrossOriginClientDataIsRefused`, `KeySignInCodeFlowTest` |
| An approved `ClientId` at start and at assertion, and the request bound to it | `SecurityKeyCeremonyController`, `KeySignInService.AssertNativeAsync` | `SecurityKeyCeremonyControllerTest.OnlyAnApprovedClientMayStartOrFinishANativeSignIn`, `NativeKeySignInTest.AnotherClientRegistrationCannotFinishTheRequest` |
| The verifier before the assertion is spent; one assertion per request | `KeySignInService.AssertNativeAsync` | `NativeKeySignInTest.AWrongVerifierIsRefusedBeforeTheAssertionIsSpentAndEndsTheRequest`, `NativeKeySignInTest.ANativeRequestTakesOneAssertion` |
| Page and native requests and tickets never cross | `KeySignInService`, `EnrolmentTicketService.Misuse` | `NativeKeySignInTest.ThePageCannotAdvanceANativeRequest`, `NativeKeySignInTest.TheNativeRouteCannotFinishAPageRequest`, `NativeKeySignInTest.APageStartCannotClaimTheNativeRedirectEvenWhenAnOperatorListsIt`, `NativeEnrolmentTicketTest.TheNativeRouteRefusesAPageTicketAndSpendsIt` |
| The new anonymous routes carry their reason; the ticket route needs a session and is allowed during enrolment and as third-line self-service | `SecurityKeyCeremonyController`, `WebAuthnController` | `ControllerAuthorizationInventoryTest`, `EnrolmentOnlyInventoryTest`, `ThirdLineReadOnlyInventoryTest` |

The regression tests marked [R] in `NativeKeySignInTest` and `NativeEnrolmentTicketTest` were observed
failing with their rule removed (the page/native checks, the early `ClientId` check, the ticket's
presenter checks).

### Library

`Yubico.YubiKey` 1.18.2 (`src/Directory.Packages.props`), Apache-2.0, depends on `Yubico.Core` and the
native `Yubico.NativeShims` (glibc 2.28+ on Linux). It asks for `System.Formats.Cbor` 10.0.15, which
carries a high-severity advisory (GHSA-jhxf-6qff-p2jg); the desktop references 11.0.1 directly, and
`dotnet list package --vulnerable --include-transitive` reports nothing for `GUIClient`. The adapter is
`GUIClient/Tools/SecurityKeys/Ctap/YubicoSecurityKeyAuthenticator.cs`; everything that decides what the
key signs is in the Avalonia-free files beside it, behind `ISecurityKeyAuthenticator`.

Platform notes, none observed with a physical key:

- **Windows**: raw FIDO HID needs an elevated process (Windows 10 1903 and later). Unelevated, the
  dialog says so (`SecurityKeyElevationRequiredMSG`) and nothing touches the device.
- **Linux**: the user needs read and write access to the key's `/dev/hidraw*` node (the udev rules most
  distributions ship for FIDO keys). The snap plugs `u2f-devices`. The Flatpak sandbox has no grant
  narrower than `--device=all`, which the manifest deliberately withholds, so a Flatpak install needs a
  per-machine `flatpak override --device=all` or reports that no key was found.
- **macOS**: the bundle is not sandboxed, so IOKit HID needs no entitlement; the Yubico native library
  is re-signed with the bundle.

### Known limits (T446)

- Not observed with a physical key, on Windows or on Linux (T539).

- A key holding several NetRisk accounts answers with the first; a browser would ask which.
- Enrolment asks for the PIN twice: registration and confirmation are separate device sessions.
- A ceremony that fails on the key's side leaves its ticket to expire (five minutes), when the pending
  key is deleted; the same key can be registered again at once with a new ticket.
- The forced-enrolment screen no longer notices an administrator lifting the requirement while it is
  open (the browser flow's poll did); signing out and in again does.

## Out of scope

- A Windows `webauthn.dll` backend (no elevation, Windows' own PIN dialog, remote-desktop redirection,
  T540) and a vendor-neutral CTAP2 transport for non-YubiKey keys on the desktop (T541): follow-ups of
  T446.
- Platform passkeys (Windows Hello, Touch ID, phone passkeys). Keys for federated accounts are now a
  second factor only (T495); they never replace the identity provider's credential.
- Recording in the session how it was authenticated. The handler would have to carry such a claim
  through every renewal first. Requiring a key for a single sensitive action (step-up) needs no such
  claim and is built for one action, approving a plugin, by asking for a fresh assertion each time
  (`ISecurityKeyStepUpService`, T620, [S79](plugin-extensions.md) D2.4); no other action asks for it.
- Merging FaceID and security keys into one factor registry.

## Delivered differently

Where the build departs from the text above, the build is right; the reason is each item's evidence.

- `security_key_events.user_id`, the actor and the credential ids are **nullable with ON DELETE SET NULL**
  and `id` is bigint, so history survives deleting a user (`SecurityKeySignInSchemaTests`).
- The token request carries `RedirectUri`, and the code is bound to it as well as to the PKCE challenge.
- Registration is **only through tickets**. The old `register/begin|complete`, the anonymous assertion
  and recovery routes and administrator recovery-code generation were removed.
- In enrolment-code mode an enrolment-only Password account also needs a code unless its own session was
  opened by one; an enrolment-only key account needs the code too, which closes a session-theft takeover
  found in review (`EnrolmentTicketProofTest`).
- The on-behalf ticket shares the self-service route; the admin rule lives in the service.
- Revoking a key is administrator-only. An administrator cannot issue a code for, or flag, their own
  account (422 `security_key_enrolment_own_account`).
- `AuthenticatedUserInfo` is on the enrolment-only allowlist (the desktop reads the state there). Must-enrol
  is true for a SAML account only through its own flag (T495).
- Revoke, remove, console reset and return-to-password end **every** session with no 30 s tolerance
  (`ServerServices/Security/SessionCutoff.cs`; `SecurityKeySessionCutoffTest`). Ordinary password changes
  keep the tolerance. Unused enrolment codes are withdrawn when an account stops having to enrol, and a
  code for such an account is refused and spent (`EnrolmentCodeTest`).
- The FIDO metadata blob is verified offline against a pinned GlobalSign R3 root (thumbprint check, no
  CRLs); a stale `nextUpdate` is only logged. An allow-list needs `attestation=direct` and a verified blob
  listing every allowed model, or the API refuses to start.
- A return to password leaves the random password bytes until the user follows the reset link;
  `VerifyPassword` refuses any non-bcrypt stored value.
- Pending sign-in requests and ceremonies are capped (10,000 total, 50 per address; the 429 carries
  Retry-After 60), and the exchange re-checks the key is unrevoked (`KeySignInCapacityTest`).
- Library facts that differed from this spec: on a clone Fido2NetLib 4.3.3 throws before NetRisk's own
  counter check, and a missing metadata entry is not an error in the library (the policy check enforces the
  allow-list).
- The schema script is `121.sql`; `SchemaUpgradePhases.yaml` stops at v83 so it has no entry.

## Known limits

Enrolment-code sessions are tracked in memory, so their revocation does not survive a restart or reach a
second API instance; the risk portal's key sign-in session is in memory too (sticky sessions behind a load
balancer); a narrow race remains between redeeming a code and confirming a key; the cut-off trusts the
instances' clocks. Not confirmed: whether Fido2NetLib enforces REVOKED metadata status reports. Open
pre-existing items: Basic still skips bcrypt for a disabled or locked-out login; `VerifyPassword` throws a
plain exception for a SAML login; `RestService.GetClient` leaves the last authenticator on shared options.
