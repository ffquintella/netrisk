namespace Model.Exceptions;

/// <summary>
/// The credential master key could not be read and, by configuration, must not be created (T405, S57): with
/// <c>Secrets:MasterKeyManagedExternally</c> set, the key is one externally managed file, and a key minted in its place
/// would silently orphan every stored credential. The message names the file and the remedy, never the key.
/// </summary>
public class MasterKeyUnavailableException : Exception
{
    public MasterKeyUnavailableException(string message) : base(message)
    {
    }

    public MasterKeyUnavailableException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
