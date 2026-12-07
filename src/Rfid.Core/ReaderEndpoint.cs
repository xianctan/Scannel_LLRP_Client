namespace Rfid.Core;

public sealed record ReaderEndpoint(string Host, int Port = 5084)
{
    public override string ToString() => $"{Host}:{Port}";
}

