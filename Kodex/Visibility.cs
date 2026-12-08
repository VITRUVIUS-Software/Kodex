using Kodex.Marks;
using Kodex.Packs;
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

    /// <summary>The one organization that sees it when <see cref="Visibility"/> is <see cref="Kodex.Visibility.Organization"/>; null = the whole instance.</summary>
    Id? OrganizationId { get; }
}

/// <summary>Who can see a mark or a pack, in one place: <see cref="VisibleTo"/>, so lists are filtered in the database.</summary>
public static class Visibility
{
    public const string Private = "private";

    /// <summary>The people of <see cref="IShared.OrganizationId"/>; every admitted person while the instance has no <see cref="Organizations"/>.</summary>
    public const string Organization = "organization";

    /// <summary>The people in <see cref="IShared.SharedWith"/>.</summary>
    public const string People = "people";

    /// <summary>Packs only: every admitted person and, while anonymous reading is on, every anonymous reader.</summary>
    public const string Everyone = "everyone";

    /// <summary>
    /// The items <paramref name="viewer"/> sees. The viewer is a signed-in person (so admitted and not removed: the sign-in
    /// refuses everyone else) or null, an anonymous reader. An owner who is removed or not admitted is hidden: their things
    /// are seen by nobody, the owner included. <c>shared_with</c> is a uuid[] checked with <c>= any(...)</c>.
    /// <paramref name="organizations"/> are the viewer's, null = the whole instance is one. A thing shared before organizations
    /// were switched on (or while they were) names none of the viewer's, so it stays with its owner until shared again.
    /// </summary>
    public static IQueryable<T> VisibleTo<T>(this IQueryable<T> items, KodexDbContext database, Id? viewer, IReadOnlyList<Organization>? organizations)
        where T : class, IShared
    {
        if (viewer is not { } me)
        {
            return items.Where(x => x.Visibility == Everyone);
        }
        var whole = organizations is null;
        var mine = organizations?.Select(o => o.Id).ToArray() ?? [];
        return items.Where(x => x.Visibility == Everyone
            || (database.Set<Person>().Any(p => p.Id == x.OwnerId && p.Admitted && !p.Removed)
                && (x.OwnerId == me
                    || (x.Visibility == Organization && (whole ? x.OrganizationId == null : x.OrganizationId != null && mine.Contains(x.OrganizationId.Value)))
                    || (x.Visibility == People && x.SharedWith.Contains(me)))));
    }

    /// <summary>
    /// Whom <paramref name="me"/> can name: the whole instance, or with organizations only colleagues, as others must not even be listed.
    /// Those already named stay, so the owner can keep them or take them off after they left.
    /// </summary>
    internal static IQueryable<Person> Choosable(KodexDbContext database, Id me, IReadOnlyList<Organization>? organizations)
    {
        var people = database.Set<Person>().Where(p => p.Admitted && !p.Removed);
        if (organizations is null)
        {
            return people;
        }
        var accounts = organizations.SelectMany(o => o.Members).Distinct().ToArray();
        return people.Where(p => (p.AccountId != null && accounts.Contains(p.AccountId))
            || database.Set<Mark>().Any(m => m.OwnerId == me && m.SharedWith.Contains(p.Id))
            || database.Set<Pack>().Any(x => x.OwnerId == me && x.SharedWith.Contains(p.Id)));
    }

    /// <summary>
    /// What to keep for a new thing of <paramref name="me"/> (<paramref name="current"/> null) or a changed one, where absent fields stay;
    /// null when it is not valid. <see cref="Everyone"/> is not valid here; a pack, the only place it is allowed, checks it before.
    /// </summary>
    internal static async Task<Sharing?> ResolveAsync(
        KodexDbContext database, Id me, IReadOnlyList<Organization>? organizations, Sharing? current, SharingInput input, CancellationToken cancellationToken)
    {
        // Outside "people" the list means nothing: kept empty, so a later switch to "people" does not reveal it to a forgotten list.
        switch (input.Visibility ?? current?.Visibility ?? Private)
        {
            case Private:
                return new(Private, [], null);
            // Not checked again: the owner may have left the organization since, and a note edit must not fail for it.
            case Organization when current?.Visibility == Organization && (input.OrganizationId is null || input.OrganizationId == current.OrganizationId):
                return current;
            case Organization when organizations is null:
                return input.OrganizationId is null ? new(Organization, [], null) : null;
            case Organization:
                var organization = input.OrganizationId ?? (organizations.Count == 1 ? organizations[0].Id : null);
                return organizations.Any(o => o.Id == organization) ? new(Organization, [], organization) : null;
            // Only a new list is checked: someone on the kept one may have been removed since.
            case People when current?.Visibility == People && input.SharedWith is null:
                return current;
            case People:
                var ids = (input.SharedWith ?? []).Distinct().ToArray();
                var known = await Choosable(database, me, organizations).CountAsync(p => ids.Contains(p.Id), cancellationToken);
                return known == ids.Length ? new(People, ids, null) : null;
            default:
                return null;
        }
    }
}

/// <summary>Who sees a thing: <see cref="OrganizationId"/> for <see cref="Kodex.Visibility.Organization"/>, <see cref="SharedWith"/> for <see cref="Kodex.Visibility.People"/>.</summary>
internal sealed record Sharing(string Visibility, Id[] SharedWith, Id? OrganizationId);

/// <summary>The same as a request gives it.</summary>
internal sealed record SharingInput(string? Visibility, Id[]? SharedWith, Id? OrganizationId);
