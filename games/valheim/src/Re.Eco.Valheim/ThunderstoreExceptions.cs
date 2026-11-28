namespace Re.Eco.Valheim;

/// <summary>A Thunderstore failure with a stable category so a surface can react without parsing
/// the message. The category is an exception type; callers catch the specific type.</summary>
public class ThunderstoreException : Exception
{
    /// <summary>Creates a failure with a message and optional inner cause.</summary>
    public ThunderstoreException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>The requested package or version does not exist.</summary>
public sealed class ThunderstoreNotFoundException : ThunderstoreException
{
    /// <summary>Creates a not-found failure naming the requested package.</summary>
    public ThunderstoreNotFoundException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>Thunderstore refused the request with HTTP 429.</summary>
public sealed class ThunderstoreRateLimitedException : ThunderstoreException
{
    /// <summary>Creates a rate-limit failure.</summary>
    public ThunderstoreRateLimitedException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>The request could not reach Thunderstore or Thunderstore failed unexpectedly.</summary>
public sealed class ThunderstoreNetworkException : ThunderstoreException
{
    /// <summary>Creates a network or server failure.</summary>
    public ThunderstoreNetworkException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}
