using Kodex.People;
using Kodex.Platform;

namespace Kodex;

/// <summary>Something a person owns and shares: a mark or a pack.</summary>
public interface IShared
{
    Id OwnerId { get; }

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

    /// <summary>Packs only.</summary>
    public const string Everyone = "everyone";

    // The viewer is a signed-in person, so admitted and not removed: the sign-in refuses everyone else.
    // A removed owner's things are seen by nobody, the owner included.
    public static bool CanSee(Id viewer, Id owner, bool ownerRemoved, string visibility, IReadOnlyCollection<Id> sharedWith) =>
        !ownerRemoved && (owner == viewer || visibility == Organization || (visibility == People && sharedWith.Contains(viewer)));

    /// <summary><see cref="CanSee"/> as a query; <c>shared_with</c> is a uuid[] checked with <c>= any(...)</c>.</summary>
    public static IQueryable<T> VisibleTo<T>(this IQueryable<T> items, KodexDbContext database, Id viewer)
        where T : class, IShared =>
        items.Where(x => database.Set<Person>().Any(p => p.Id == x.OwnerId && !p.Removed)
            && (x.OwnerId == viewer || x.Visibility == Organization || (x.Visibility == People && x.SharedWith.Contains(viewer))));
}
