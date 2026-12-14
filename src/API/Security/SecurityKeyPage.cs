using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;

namespace API.Security;

/// <summary>
/// The ceremony page (S60 T433): one HTML document, one script and one stylesheet, served by controller actions. No inline
/// script or style; the strings travel as one HTML-encoded JSON attribute, and the script writes text only, never markup.
/// </summary>
public static class SecurityKeyPage
{
    /// <summary>The page's policy: its own script, style and fetches, nothing framed, nothing third-party.</summary>
    public const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self'; " +
        "base-uri 'none'; form-action 'none'; frame-ancestors 'none'; require-trusted-types-for 'script'";

    public const string PermissionsPolicy =
        "publickey-credentials-get=(self), publickey-credentials-create=(self), camera=(), microphone=(), geolocation=()";

    /// <summary>The page in sign-in mode: the request id goes in the fragment, which reaches no server log.</summary>
    public static string SignInUrl(string origin, string requestId) =>
        $"{origin.TrimEnd('/')}/Authentication/key/page#mode=signin&request={Uri.EscapeDataString(requestId)}";

    /// <summary>The page in registration mode, for a ticket.</summary>
    public static string RegistrationUrl(string origin, string ticket) =>
        $"{origin.TrimEnd('/')}/Authentication/key/page#mode=register&ticket={Uri.EscapeDataString(ticket)}";

    /// <summary>"pt" when the browser's first acceptable language is Portuguese, else "en".</summary>
    public static string LanguageFor(string? acceptLanguage)
    {
        var first = (acceptLanguage ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => part.Split(';')[0].Trim())
            .FirstOrDefault(tag => tag.Length > 0 && tag != "*");

        return first != null && first.StartsWith("pt", StringComparison.OrdinalIgnoreCase) ? "pt" : "en";
    }

    public static string Html(string language)
    {
        var strings = Strings(language);
        var json = JsonSerializer.Serialize(strings);
        string E(string value) => WebUtility.HtmlEncode(value);

        return "<!doctype html>\n" +
               $"<html lang=\"{E(language)}\">\n<head>\n<meta charset=\"utf-8\">\n" +
               "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n" +
               "<meta name=\"referrer\" content=\"no-referrer\">\n" +
               $"<title>{E(strings["title"])}</title>\n" +
               "<link rel=\"stylesheet\" href=\"page.css\">\n</head>\n" +
               $"<body data-strings=\"{E(json)}\">\n<main>\n" +
               $"<h1>{E(strings["title"])}</h1>\n" +
               "<p id=\"account\" class=\"account\" hidden></p>\n" +
               "<p id=\"requester\" class=\"requester\" hidden></p>\n" +
               $"<p id=\"message\" role=\"status\" aria-live=\"polite\">{E(strings["noscript"])}</p>\n" +
               $"<label id=\"name-box\" hidden>{E(strings["keyName"])}<input id=\"name\" maxlength=\"100\" autocomplete=\"off\"></label>\n" +
               "<button id=\"go\" type=\"button\" hidden></button>\n" +
               "</main>\n<script src=\"page.js\"></script>\n</body>\n</html>\n";
    }

    public const string Css = """
        :root { color-scheme: light dark; font-family: system-ui, sans-serif; }
        [hidden] { display: none !important; }
        body { margin: 0; display: flex; justify-content: center; }
        main { max-width: 32rem; padding: 2rem 1rem; }
        h1 { font-size: 1.4rem; }
        .account { font-weight: 600; }
        .requester { opacity: 0.8; }
        label { display: block; margin: 1rem 0; }
        input { display: block; width: 100%; margin-top: 0.25rem; padding: 0.4rem; box-sizing: border-box; }
        button { padding: 0.6rem 1.2rem; font-size: 1rem; cursor: pointer; }
        """;

    public const string Script = """
        (function () {
          'use strict';
          var S = JSON.parse(document.body.getAttribute('data-strings') || '{}');
          var params = new URLSearchParams(window.location.hash.slice(1));
          // The id or ticket leaves the address bar and the history at once; it lives only in this script.
          window.history.replaceState(null, '', window.location.pathname);
          var mode = params.get('mode');
          var requestId = params.get('request');
          var ticket = params.get('ticket');
          var message = document.getElementById('message');
          var go = document.getElementById('go');
          var account = document.getElementById('account');
          var requester = document.getElementById('requester');
          var nameBox = document.getElementById('name-box');
          var nameInput = document.getElementById('name');

          function say(text) { message.textContent = text; }
          function toBuffer(value) {
            var base64 = value.replace(/-/g, '+').replace(/_/g, '/');
            while (base64.length % 4) { base64 += '='; }
            var raw = window.atob(base64);
            var bytes = new Uint8Array(raw.length);
            for (var i = 0; i < raw.length; i++) { bytes[i] = raw.charCodeAt(i); }
            return bytes.buffer;
          }
          function toBase64Url(buffer) {
            if (!buffer) { return null; }
            var bytes = new Uint8Array(buffer);
            var raw = '';
            for (var i = 0; i < bytes.length; i++) { raw += String.fromCharCode(bytes[i]); }
            return window.btoa(raw).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
          }
          function clean(value) {
            if (Array.isArray(value)) { return value.map(clean); }
            if (value && typeof value === 'object') {
              var copy = {};
              Object.keys(value).forEach(function (key) {
                if (value[key] !== null && value[key] !== undefined) { copy[key] = clean(value[key]); }
              });
              return copy;
            }
            return value;
          }
          function requestOptions(json) {
            var o = clean(JSON.parse(json));
            delete o.status; delete o.errorMessage;
            o.challenge = toBuffer(o.challenge);
            (o.allowCredentials || []).forEach(function (c) { c.id = toBuffer(c.id); });
            o.hints = ['security-key'];
            return o;
          }
          function creationOptions(json) {
            var o = clean(JSON.parse(json));
            delete o.status; delete o.errorMessage;
            o.challenge = toBuffer(o.challenge);
            o.user.id = toBuffer(o.user.id);
            (o.excludeCredentials || []).forEach(function (c) { c.id = toBuffer(c.id); });
            o.hints = ['security-key'];
            return o;
          }
          function assertionJson(c) {
            return JSON.stringify({
              id: c.id, rawId: toBase64Url(c.rawId), type: c.type,
              response: {
                authenticatorData: toBase64Url(c.response.authenticatorData),
                clientDataJSON: toBase64Url(c.response.clientDataJSON),
                signature: toBase64Url(c.response.signature),
                userHandle: toBase64Url(c.response.userHandle)
              },
              clientExtensionResults: c.getClientExtensionResults ? c.getClientExtensionResults() : {}
            });
          }
          function attestationJson(c) {
            return JSON.stringify({
              id: c.id, rawId: toBase64Url(c.rawId), type: c.type,
              response: {
                attestationObject: toBase64Url(c.response.attestationObject),
                clientDataJSON: toBase64Url(c.response.clientDataJSON),
                transports: c.response.getTransports ? c.response.getTransports() : []
              },
              clientExtensionResults: c.getClientExtensionResults ? c.getClientExtensionResults() : {}
            });
          }
          function post(path, body) {
            return window.fetch(path, {
              method: 'POST', credentials: 'omit', cache: 'no-store', referrerPolicy: 'no-referrer',
              headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body)
            }).then(function (r) { if (!r.ok) { throw new Error('status ' + r.status); } return r.json(); });
          }
          function click(label) {
            return new Promise(function (resolve) {
              go.textContent = label;
              go.hidden = false;
              go.onclick = function () { go.hidden = true; resolve(); };
            });
          }
          // A cancelled or timed-out browser prompt is retried with the same options: nothing was sent yet.
          async function ceremony(label, run) {
            for (;;) {
              await click(label);
              say(S.working);
              try { return await run(); } catch (e) { say(S.cancelled); }
            }
          }

          async function signIn() {
            if (!requestId) { say(S.invalidLink); return; }
            var step = await post('signin/options', { requestId: requestId });
            if (!step.ok) { say(S.signInRefused); return; }
            say(S.signInIntro);
            var options = requestOptions(step.optionsJson);
            var credential = await ceremony(S.useKey, function () {
              return navigator.credentials.get({ publicKey: options });
            });
            var done = await post('signin/assert', { requestId: requestId, assertion: assertionJson(credential) });
            if (!done.ok || !done.redirectTo) { say(S.signInRefused); return; }
            say(S.signInDone);
            window.location.replace(done.redirectTo);
          }

          function failureText(failure) {
            if (failure === 'userNotVerified') { return S.failureUv; }
            if (failure === 'backupEligible') { return S.failureSynced; }
            if (failure === 'authenticatorNotAllowed') { return S.failureModel; }
            return S.registerFailed;
          }

          async function register() {
            if (!ticket) { say(S.invalidLink); return; }
            var step = await post('ticket', { ticket: ticket });
            for (;;) {
              if (step.accountName) {
                account.textContent = S.registeringFor + ' ' + step.accountName + ' (' + step.accountLogin + ')';
                account.hidden = false;
              }
              if (step.onBehalf && step.requesterName) {
                requester.textContent = S.requestedBy + ' ' + step.requesterName;
                requester.hidden = false;
              }
              if (step.stage === 'done') { say(step.switched ? S.registerDone + ' ' + S.switched : S.registerDone); return; }
              if (step.stage === 'failed' || !step.optionsJson) { say(failureText(step.failure)); return; }

              if (step.stage === 'register') {
                say(S.registerIntro);
                nameBox.hidden = false;
                var creation = creationOptions(step.optionsJson);
                var created = await ceremony(S.registerKey, function () {
                  return navigator.credentials.create({ publicKey: creation });
                });
                nameBox.hidden = true;
                step = await post('ticket', { ticket: ticket, response: attestationJson(created), name: nameInput.value });
              } else {
                say(step.stage === 'proof' ? S.proofIntro : S.confirmIntro);
                var request = requestOptions(step.optionsJson);
                var asserted = await ceremony(S.useKey, function () {
                  return navigator.credentials.get({ publicKey: request });
                });
                step = await post('ticket', { ticket: ticket, response: assertionJson(asserted) });
              }
            }
          }

          if (!window.PublicKeyCredential || !navigator.credentials) { say(S.unsupported); return; }
          var run = mode === 'signin' ? signIn : mode === 'register' ? register : null;
          if (!run) { say(S.invalidLink); return; }
          run().catch(function () { say(mode === 'signin' ? S.signInRefused : S.registerFailed); });
        })();
        """;

    /// <summary>The page's strings (en, pt). The refusal sentence is one, whatever the cause (S60 "Failures").</summary>
    public static IReadOnlyDictionary<string, string> Strings(string language) =>
        language == "pt" ? Portuguese : English;

    private static readonly Dictionary<string, string> English = new()
    {
        ["title"] = "NetRisk security key",
        ["noscript"] = "This page needs JavaScript.",
        ["unsupported"] = "This browser cannot use security keys.",
        ["invalidLink"] = "This link is incomplete or has expired. Start again from NetRisk.",
        ["working"] = "Follow your browser's instructions and touch your security key.",
        ["cancelled"] = "The security key did not answer. Try again.",
        ["useKey"] = "Use my security key",
        ["registerKey"] = "Register the key",
        ["keyName"] = "A name for this key (optional)",
        ["signInIntro"] = "Insert your security key to sign in to NetRisk.",
        ["signInRefused"] = "The sign-in was not accepted. Close this page and start again from NetRisk.",
        ["signInDone"] = "Signed in. You can close this page.",
        ["registeringFor"] = "Registering a security key for",
        ["requestedBy"] = "Requested by",
        ["proofIntro"] = "First, confirm it is you with one of your own security keys.",
        ["registerIntro"] = "Insert the new security key. It will ask for its PIN or fingerprint.",
        ["confirmIntro"] = "Touch the new key once more to confirm it can sign in.",
        ["registerDone"] = "The key is registered. You can close this page.",
        ["switched"] = "Your account now signs in with this key; your password no longer works.",
        ["registerFailed"] = "The key could not be registered. Close this page and start again from NetRisk.",
        ["failureUv"] = "The key must ask for a PIN or fingerprint. Set a PIN on the key and start again.",
        ["failureSynced"] = "This credential can be copied to other devices. Use a hardware security key.",
        ["failureModel"] = "This security key model is not accepted by this server."
    };

    private static readonly Dictionary<string, string> Portuguese = new()
    {
        ["title"] = "Chave de segurança NetRisk",
        ["noscript"] = "Esta página precisa de JavaScript.",
        ["unsupported"] = "Este navegador não suporta chaves de segurança.",
        ["invalidLink"] = "Este link está incompleto ou expirou. Recomece pelo NetRisk.",
        ["working"] = "Siga as instruções do navegador e toque na sua chave de segurança.",
        ["cancelled"] = "A chave de segurança não respondeu. Tente novamente.",
        ["useKey"] = "Usar minha chave de segurança",
        ["registerKey"] = "Registrar a chave",
        ["keyName"] = "Um nome para esta chave (opcional)",
        ["signInIntro"] = "Insira sua chave de segurança para entrar no NetRisk.",
        ["signInRefused"] = "O acesso não foi aceito. Feche esta página e recomece pelo NetRisk.",
        ["signInDone"] = "Acesso concluído. Você pode fechar esta página.",
        ["registeringFor"] = "Registrando uma chave de segurança para",
        ["requestedBy"] = "Solicitado por",
        ["proofIntro"] = "Primeiro, confirme que é você com uma das suas próprias chaves de segurança.",
        ["registerIntro"] = "Insira a nova chave de segurança. Ela pedirá o PIN ou a digital.",
        ["confirmIntro"] = "Toque na nova chave mais uma vez para confirmar que ela entra.",
        ["registerDone"] = "A chave foi registrada. Você pode fechar esta página.",
        ["switched"] = "Sua conta agora entra com esta chave; sua senha não funciona mais.",
        ["registerFailed"] = "Não foi possível registrar a chave. Feche esta página e recomece pelo NetRisk.",
        ["failureUv"] = "A chave precisa pedir PIN ou digital. Defina um PIN na chave e recomece.",
        ["failureSynced"] = "Esta credencial pode ser copiada para outros dispositivos. Use uma chave de segurança física.",
        ["failureModel"] = "Este modelo de chave de segurança não é aceito por este servidor."
    };
}
