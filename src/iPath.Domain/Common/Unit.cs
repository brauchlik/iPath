namespace iPath.Domain.Common;

// The value of a successful Result that has nothing to return.
public readonly record struct Unit
{
    public static Unit Value => default;
}
