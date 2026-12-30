namespace Mecmon.Core;

public sealed class UpsProtocolException : Exception
{
    public UpsProtocolException()
    {
    }

    public UpsProtocolException(string message)
        : base(message)
    {
    }

    public UpsProtocolException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
