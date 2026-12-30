namespace Mecmon.Core;

public sealed class UpsTransportException : Exception
{
    public UpsTransportException()
    {
    }

    public UpsTransportException(string message)
        : base(message)
    {
    }

    public UpsTransportException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
