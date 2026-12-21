using System;

namespace Model.Exceptions;

/// <summary>
/// T569: the server refused an entity write (409 <c>entity_configuration_changed</c>) because the body declared an
/// entity-configuration version that is no longer the server's. Nothing was written. The client service has already
/// dropped its cached configuration, so the next read fetches the server's; whoever built the body from the old one
/// reloads it and lets the user save again.
/// </summary>
public class EntitiesConfigurationChangedException(string message, Exception? innerException = null)
    : Exception(message, innerException);
