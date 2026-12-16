using System.Text;
using Rfid.Core;

namespace Rfid.Service;

/// <summary>The body of <c>POST /api/readers/{id}/access</c>. Passwords are 8 hex digits, used for this one call and never kept.</summary>
public sealed record AccessRequest(
    uint AccessSpecId,
    string Epc,
    IReadOnlyList<AccessOperationRequest>? Operations,
    ushort AntennaId = 0,
    uint RoSpecId = 0,
    bool Confirm = false,
    bool ConfirmKill = false,
    string? ConfirmEpc = null);

public sealed record AccessOperationRequest(
    string Kind,
    ushort OpSpecId,
    string? Bank = null,
    ushort WordPointer = 0,
    ushort WordCount = 0,
    string? DataHex = null,
    IReadOnlyList<AccessLockRequest>? Locks = null,
    string? AccessPassword = null,
    string? KillPassword = null)
{
    // The generated ToString would print the passwords.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"Kind = {Kind}, OpSpecId = {OpSpecId}");
        return true;
    }
}

public sealed record AccessLockRequest(string Field, string Privilege);

/// <summary>A request the service refuses before it touches the reader. Its message never contains a password.</summary>
public sealed class AccessRequestException(int statusCode, string code, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;

    /// <summary>A short machine-readable reason, such as <c>confirmation_required</c> or <c>bad_request</c>.</summary>
    public string Code { get; } = code;
}

public static class AccessRequestParser
{
    /// <summary>
    /// Turns the request into a validated plan, or throws <see cref="AccessRequestException"/>: 400 for a request that
    /// cannot be understood, 403 <c>confirmation_required</c> for a plan that changes a tag without the owner's confirmation.
    /// </summary>
    public static TagAccessPlan Parse(AccessRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Operations is null || request.Operations.Count == 0)
        {
            throw BadRequest("The request needs a list of operations.");
        }
        if (string.IsNullOrWhiteSpace(request.Epc))
        {
            throw BadRequest("The request needs the EPC of the tag.");
        }

        var operations = new List<TagOperation>();
        foreach (var (operation, index) in request.Operations.Select((operation, index) => (operation, index)))
        {
            operations.Add(ParseOperation(operation, index + 1));
        }

        var plan = new TagAccessPlan(
            request.AccessSpecId,
            request.Epc,
            operations,
            request.AntennaId,
            request.RoSpecId);
        try
        {
            plan.Validate();
        }
        catch (ArgumentException exception)
        {
            throw BadRequest(exception.Message);
        }

        if (plan.ChangesTag && !request.Confirm)
        {
            throw new AccessRequestException(
                StatusCodes.Status403Forbidden,
                "confirmation_required",
                "Writing, locking and killing change the tag: send \"confirm\": true to go ahead.");
        }
        if (plan.Kills && (!request.ConfirmKill || !SameEpc(request.ConfirmEpc, request.Epc)))
        {
            throw new AccessRequestException(
                StatusCodes.Status403Forbidden,
                "confirmation_required",
                "A kill is permanent: send \"confirmKill\": true and the tag's EPC again as \"confirmEpc\".");
        }
        return plan;
    }

    private static bool SameEpc(string? typed, string epc) =>
        !string.IsNullOrWhiteSpace(typed) && Normalize(typed).Equals(Normalize(epc), StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string text) =>
        new(text.Where(character => !char.IsWhiteSpace(character) && character is not '-' and not ':').ToArray());

    private static TagOperation ParseOperation(AccessOperationRequest operation, int number)
    {
        var where = $"Operation {number}";
        switch (operation.Kind?.Trim().ToLowerInvariant())
        {
            case "read":
                return new ReadOperation(
                    operation.OpSpecId,
                    ParseBank(operation.Bank, where),
                    operation.WordPointer,
                    operation.WordCount,
                    ParsePassword(operation.AccessPassword, "access password", where));
            case "write":
                return new WriteOperation(
                    operation.OpSpecId,
                    ParseBank(operation.Bank, where),
                    operation.WordPointer,
                    operation.DataHex ?? throw BadRequest($"{where}: a write needs dataHex."),
                    ParsePassword(operation.AccessPassword, "access password", where));
            case "lock":
                if (operation.Locks is null || operation.Locks.Count == 0)
                {
                    throw BadRequest($"{where}: a lock needs a list of locks.");
                }
                return new LockOperation(
                    operation.OpSpecId,
                    operation.Locks.Select(setting => new LockSetting(
                        ParseName<LockField>(setting.Field, "lock field", where),
                        ParseName<LockPrivilege>(setting.Privilege, "lock privilege", where))).ToArray(),
                    ParsePassword(operation.AccessPassword, "access password", where));
            case "kill":
                return new KillOperation(
                    operation.OpSpecId,
                    ParsePassword(operation.KillPassword, "kill password", where, required: true));
            default:
                throw BadRequest($"{where}: the kind must be read, write, lock or kill.");
        }
    }

    private static TagMemoryBank ParseBank(string? bank, string where) =>
        ParseName<TagMemoryBank>(bank, "memory bank", where);

    private static T ParseName<T>(string? text, string what, string where) where T : struct, Enum
    {
        // Names only ("tid", "unlock"), not numbers: Enum.TryParse would accept "7".
        if (string.IsNullOrWhiteSpace(text) || char.IsDigit(text.Trim()[0]) ||
            !Enum.TryParse<T>(text.Replace("-", "").Replace("_", "").Trim(), ignoreCase: true, out var value) ||
            !Enum.IsDefined(value))
        {
            throw BadRequest($"{where}: unknown {what}.");
        }
        return value;
    }

    /// <summary>8 hex digits. The message names the field but never repeats what was typed.</summary>
    private static uint ParsePassword(string? text, string what, string where, bool required = false)
    {
        if (string.IsNullOrEmpty(text))
        {
            return required ? throw BadRequest($"{where}: the {what} is needed.") : 0u;
        }
        if (text.Length != 8 || !text.All(Uri.IsHexDigit))
        {
            throw BadRequest($"{where}: the {what} must be exactly 8 hexadecimal digits.");
        }
        return Convert.ToUInt32(text, 16);
    }

    private static AccessRequestException BadRequest(string message) =>
        new(StatusCodes.Status400BadRequest, "bad_request", message);
}
