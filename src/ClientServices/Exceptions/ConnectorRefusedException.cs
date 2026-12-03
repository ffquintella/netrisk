using Model.Exceptions;

namespace ClientServices.Exceptions;

/// <summary>
/// A refusal from <c>/Connectors</c>: the server's <c>{ error, message, field }</c> body, kept apart so a screen can
/// show its own localized sentence for a known <see cref="InvalidHttpRequestException.ErrorCode"/> and mark the
/// <see cref="Field"/> it names. The message is the server's, which never carries a secret value.
/// </summary>
public class ConnectorRefusedException(string message, string url, string method, string? field)
    : InvalidHttpRequestException(message, url, method)
{
    /// <summary>The field key the refusal names, or null.</summary>
    public string? Field { get; } = field;
}
