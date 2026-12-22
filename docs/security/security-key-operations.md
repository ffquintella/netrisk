# Security-key sign-in: operator guide

> Spec [S60](../features/security-key-login.md) · Milestone M70 · Task T445.
> Nothing here has been observed with a physical key yet; the steps follow the code and its tests.

## Before the first key

- **The relying-party id is fixed to the API host** (`authentication:webauthn:relyingPartyId`, with
  `origins`). A key registered under one id does not work under another, so changing the host name
  or the id strands every registered key. Decide it once; plan a re-enrolment (`resetSignIn`, below)
  if it ever changes.
- `authentication:securityKey:enabled` turns the feature on. `deviceBoundOnly` (default) refuses
  passkeys that can sync between devices. `enrolmentProof` is `password` (a password account proves
  itself with its password) or `code` (an administrator-issued enrolment code is needed first);
  `enrolmentCodeMinutes` sets the code lifetime.
- To accept YubiKeys only, set `allowedAaguids`, `attestation=direct` and `metadataPath` to a FIDO
  metadata blob that lists every allowed model. The API **refuses to start** if the list cannot be
  enforced; it never trusts an unverified model.
- `authentication:requireHardwareFactorForAdmins` makes administrators register a key.
- Desktop and portal clients must be approved clients (`ClientId`); the portal also needs
  `Portal:KeySignInRedirectUri`, an exact URL in `app:allowedRedirectUris`.
- **List the address desktops connect to in `authentication:webauthn:origins`** (T446). The desktop
  writes the origin of its own `Server` setting into every ceremony, and the API refuses an origin it
  does not list. That host must also be the relying-party id or a name under it.
- Desktops must validate the server's TLS certificate: a client with `Server:AllowInvalidCertificate`
  refuses to run a key ceremony.
- **Windows desktops** must start NetRisk with "Run as administrator" to use a key: raw FIDO HID access
  needs an elevated process on Windows 10 1903 and later. Unelevated, the dialog says so.
- **Linux desktops** need read/write access to the key's `/dev/hidraw*` (the FIDO udev rules most
  distributions ship). The snap gets it through `u2f-devices`; a Flatpak install needs
  `flatpak override --device=all app.netrisk.NetRisk` on that machine.
- The desktop drives **YubiKeys** (the Yubico SDK enumerates Yubico devices only). Other FIDO2 keys
  still work in the risk portal.
- Behind a load balancer, key sign-in state is in memory: use sticky sessions, or one API instance.

## Provisioning a YubiKey

1. The user needs a FIDO2 key with a **PIN set** (YubiKey Manager or the OS security-key settings).
   User verification is required: a key without a PIN cannot register.
2. Register **two keys**. A key account cannot remove its last key, and losing the only key means a
   break-glass reset.
3. Self-service: Profile → Security keys → add. Administrator on behalf: Administração → Usuários →
   the user → register a key. The desktop runs the ceremony itself: enter the key's PIN in the dialog
   and touch the key when asked. A key account first proves itself with one of its own keys, then swaps
   to the new key when the dialog says so.
4. A new key is **pending** until it answers one sign-in assertion; registering switches the account
   to key sign-in and destroys its password. Older sessions end.

## Forcing enrolment

Administração → Usuários → "Require a security key at next sign-in". The user's next sign-in reaches
only the enrolment screen until a key is confirmed. You cannot set this on your own account.

## Losing a key or the PIN

- User still has a second key: sign in with it, remove the lost one.
- No key left: an administrator issues an **enrolment code** (Users → issue code; shown once, valid
  `enrolmentCodeMinutes`, single use, never synced). The user chooses "I have an enrolment code", gets
  an enrolment-only session, and registers a new key.
- An administrator can **return an account to password sign-in**; the user then follows the password
  reset link (the stored random password cannot be used).
- Break-glass with API access lost: `netrisk-console user resetSignIn <login>` revokes every key,
  ends every session and prints a new code once. A federated (SAML) account is refused.
- Revoking a key, removing one, a reset or a return to password ends **all** that user's sessions
  immediately.

## Audit

Every registration, confirmation, sign-in, refusal, revoke, reset, code and flag change writes a
`security_key_events` row in the same save as the change. The table is insert-only; the actor is kept
(console resets name the console). Codes, tokens and verifiers are never stored or logged.

## Open before production (human gates)

- security-team approval of the S60 norm table (session length, lockout schedule vs. the norm's 3/1 min rule,
  audit instance) and of the authenticator policy.
- Observe the portal's ceremonies with a physical YubiKey and a real browser (T433), and the desktop's
  native ceremonies on Windows (elevated), macOS and Linux (T539).
- The per-version change document (NRM §5.3.1) is produced with the release that ships database
  version 121; database version 122 belongs to T463, so ship them together or in order.
