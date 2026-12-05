// How a scrollable cursor moves before a fetch sends rows [PROTOCOL Fetch
// 'F']: NEXT, PRIOR, FIRST, LAST, ABSOLUTE J or RELATIVE J, as SQL's
// FETCH orientations (ISO/IEC 9075:1992 §13.3); the byte of each but NEXT
// is the one the protocol's tail tag 24 carries (an extension).

namespace Turborel.Data.Session;

/// <summary>An orientation's kind, of the byte the protocol writes for it.</summary>
#pragma warning disable CA1008 // NEXT is no byte the protocol writes: a Fetch without tag 24 moves NEXT.
public enum OrientationKind
#pragma warning restore CA1008
{
    /// <summary>The next row, as a Fetch without tag 24 moves.</summary>
    Next = 0,

    /// <summary>The row before.</summary>
    Prior = 1,

    /// <summary>The first row.</summary>
    First = 2,

    /// <summary>The last row.</summary>
    Last = 3,

    /// <summary>The Jth row, from the last if J is negative.</summary>
    Absolute = 4,

    /// <summary>J rows on, or back if J is negative.</summary>
    Relative = 5,
}

/// <summary>How a scrollable cursor moves before a fetch sends its rows.</summary>
/// <param name="Kind">The orientation's kind.</param>
/// <param name="Offset">J, of <see cref="OrientationKind.Absolute"/> and <see cref="OrientationKind.Relative"/>; 0 of the others.</param>
public readonly record struct Orientation(OrientationKind Kind, long Offset)
{
    /// <summary>Gets the move to the next row.</summary>
    public static Orientation Next => new(OrientationKind.Next, 0);

    /// <summary>Gets the move to the row before.</summary>
    public static Orientation Prior => new(OrientationKind.Prior, 0);

    /// <summary>Gets the move to the first row.</summary>
    public static Orientation First => new(OrientationKind.First, 0);

    /// <summary>Gets the move to the last row.</summary>
    public static Orientation Last => new(OrientationKind.Last, 0);

    /// <summary>The move to the <paramref name="row"/>th row, from the last if it is negative; 0 is before the first.</summary>
    /// <param name="row">J.</param>
    /// <returns>The move.</returns>
    public static Orientation Absolute(long row) => new(OrientationKind.Absolute, row);

    /// <summary>The move <paramref name="rows"/> rows on, or back if it is negative.</summary>
    /// <param name="rows">J.</param>
    /// <returns>The move.</returns>
    public static Orientation Relative(long rows) => new(OrientationKind.Relative, rows);
}
