using Microsoft.EntityFrameworkCore;

namespace Kodex.People;

/// <summary>
/// <c>admin add "name"</c> and <c>admin add --account sub "name"</c>: the first administrator of a new instance,
/// made on the host because nobody can sign in yet to make one through the API.
/// </summary>
public static class AdminCommand
{
    private const string Usage = """
        Usage:
          admin add "<name>"                   an administrator with an access key (printed once)
          admin add --account <sub> "<name>"   an administrator who signs in with that VITRUVIUS account
        """;

    /// <summary>Runs the command after <c>admin</c>; returns the exit code.</summary>
    public static async Task<int> RunAsync(string[] args, string? connectionString, TextWriter output, CancellationToken cancellationToken)
    {
        string? account = null;
        string name;
        switch (args)
        {
            case ["add", var only]:
                name = only;
                break;
            case ["add", "--account", var sub, var named]:
                account = sub;
                name = named;
                break;
            default:
                await output.WriteLineAsync(Usage);
                return 2;
        }
        if (string.IsNullOrWhiteSpace(name) || account is { Length: 0 })
        {
            await output.WriteLineAsync(Usage);
            return 2;
        }

        await using var services = new ServiceCollection().AddKodexDatabase(connectionString).BuildServiceProvider();
        var database = services.GetRequiredService<KodexDbContext>();
        if (account is not null)
        {
            // The account may have signed in already and be waiting on the list: admit that person rather than make a second.
            var person = await database.Set<Person>().SingleOrDefaultAsync(p => p.AccountId == account, cancellationToken);
            if (person is null)
            {
                person = new Person { AccountId = account, CreatedAt = DateTimeOffset.UtcNow };
                database.Add(person);
            }
            // A removed person is brought back: their account id is unique, so there is no other way in for them.
            var restored = person.Removed;
            person.Name = name.Trim();
            person.Admin = true;
            person.Admitted = true;
            person.Removed = false;
            await database.SaveChangesAsync(cancellationToken);
            await output.WriteLineAsync($"Administrator {person.Name} ({person.Id}) signs in with VITRUVIUS account {account}.{(restored ? " The removed person is restored." : "")}");
            return 0;
        }

        var (key, hash, hint) = AccessKeys.New();
        var admin = new Person { Name = name.Trim(), Admin = true, Admitted = true, KeyHash = hash, KeyHint = hint, CreatedAt = DateTimeOffset.UtcNow };
        database.Add(admin);
        await database.SaveChangesAsync(cancellationToken);
        await output.WriteLineAsync($"Administrator {admin.Name} ({admin.Id}). Access key, shown only now:");
        await output.WriteLineAsync(key);
        return 0;
    }
}
