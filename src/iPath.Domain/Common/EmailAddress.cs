using System.Diagnostics.CodeAnalysis;
using System.Net.Mail;

namespace iPath.Domain.Common;

public static class EmailAddress
{
    public const int MaxLength = 320;

    // A single plain address, exactly as typed (no display name, no surrounding text): the form a mail can be sent to.
    public static bool IsValid([NotNullWhen(true)] string? value) =>
        !string.IsNullOrEmpty(value)
        && value.Length <= MaxLength
        && MailAddress.TryCreate(value, out var address)
        && address.Address == value;
}
