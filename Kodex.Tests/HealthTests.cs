using Kodex.Tests.Testing;

namespace Kodex.Tests;

public sealed class HealthTests(KodexDatabase database)
{
    [Fact]
    public async Task Health_answers_without_sign_in()
    {
        await using var app = database.App();
        var response = await app.CreateClient().GetAsync("/health", TestContext.Current.CancellationToken);

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }
}
