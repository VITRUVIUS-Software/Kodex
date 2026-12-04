using Kodex.People;
using Kodex.Platform;
using Microsoft.EntityFrameworkCore;

namespace Kodex;

/// <summary>Something a person owns and shares: a mark or a pack.</summary>
public interface IShared
{
    /// <summary>Null only for <see cref="Visibility.Everyone"/>: a pack of the administrators.</summary>
    Id? OwnerId { get; }

    string Visibility { get; }

    Id[] SharedWith { get; }
}

/// <summary>
/// Who can see a mark or a pack, in one place. The rule has two forms, <see cref="CanSee"/> and
/// <see cref="VisibleTo"/> (lists are filtered in the database); a change to one is a change to both,
/// and the same cases test both.
/// </summary>
public static class Visibility
{
    public const string Private = "private";

    /// <summary>Every admitted person of the instance (the whole instance until organizations come, see the plan).</summary>
    public const string Organization = "organization";

    /// <summary>The people in <see cref="IShared.SharedWith"/>.</summary>
    public const string People = "people";

    /// <summary>Packs only: every admitted person and, while anonymous reading is on, every anonymous reader.</summary>
    public const string Everyone = "everyone";

    // The viewer is a signed-in person (so admitted and not removed: the sign-in refuses everyone else) or null, an anonymous reader.
    // An owner who is removed or not admitted is hidden: their things are seen by nobody, the owner included.
    public static bool CanSee(Id? viewer, Id? owner, bool ownerHidden, string visibility, IReadOnlyCollection<Id> sharedWith) =>
        visibility == Everyone
        || (viewer is { } me && !ownerHidden && owner is not null
            && (owner == me || visibility == Organization || (visibility == People && sharedWith.Contains(me))));

    /// <summary><see cref="CanSee"/> as a query; <c>shared_with</c> is a uuid[] checked with <c>= any(...)</c>.</summary>
    public static IQueryable<T> VisibleTo<T>(this IQueryable<T> items, KodexDbContext database, Id? viewer)
        where T : class, IShared
    {
        if (viewer is not { } me)
        {
            return items.Where(x => x.Visibility == Everyone);
        }
        return items.Where(x => x.Visibility == Everyone
            || (database.Set<Person>().Any(p => p.Id == x.OwnerId && p.Admitted && !p.Removed)
                && (x.OwnerId == me || x.Visibility == Organization || (x.Visibility == People && x.SharedWith.Contains(me)))));
    }

    /// <summary>
    /// The list to keep for <paramref name="visibility"/>, or null when it is not valid: only admitted, present people can be named.
    /// <see cref="Everyone"/> is not valid here; a pack, the only place it is allowed, checks it before.
    /// </summary>
    internal static async Task<Id[]?> SharedWithAsync(KodexDbContext database, string visibility, Id[] sharedWith, CancellationToken cancellationToken)
    {
        if (visibility is not (Private or Organization or People))
        {
            return null;
        }
        // Outside "people" the list means nothing: kept empty, so a later switch to "people" does not reveal it to a forgotten list.
        if (visibility != People)
        {
            return [];
        }
        var ids = sharedWith.Distinct().ToArray();
        var known = await database.Set<Person>().CountAsync(p => ids.Contains(p.Id) && p.Admitted && !p.Removed, cancellationToken);
        return known == ids.Length ? ids : null;
    }
}
