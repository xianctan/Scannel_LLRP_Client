namespace Llrp.Protocol;

public enum LlrpStatusCode : ushort
{
    Success = 0,
    ParameterError = 100,
    FieldError = 101,
    UnexpectedParameter = 102,
    MissingParameter = 103,
    DuplicateParameter = 104,
    OverflowParameter = 105,
    OverflowField = 106,
    UnknownParameter = 107,
    UnknownField = 108,
    UnsupportedMessage = 109,
    UnsupportedVersion = 110,
    UnsupportedParameter = 111,
    UnexpectedMessage = 112,
    DeviceError = 401
}

public sealed record LlrpStatus(
    LlrpStatusCode Code,
    string Description,
    ReadOnlyMemory<byte> ErrorParameters)
{
    public bool IsSuccess => Code is LlrpStatusCode.Success;
}

