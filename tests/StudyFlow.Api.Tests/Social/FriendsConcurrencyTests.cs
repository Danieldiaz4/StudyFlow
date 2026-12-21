using System.Net;

namespace StudyFlow.Api.Tests;

/// <summary>
/// Peticiones simultáneas sobre las mismas filas. El resultado debe ser siempre un único ganador y nunca un 500.
/// </summary>
public sealed class FriendsConcurrencyTests : SocialTestBase
{
    private const int Parallelism = 10;

    [Fact]
    public async Task AcceptRejectAndCancel_AtTheSameTime_OneWinnerAndNo500()
    {
        var sender = await RegisterAsync();
        var recipient = await RegisterAsync();
        var requestId = await SendRequestAsync(sender, recipient);

        var tasks = new List<Task<HttpResponseMessage>>();
        for (var i = 0; i < Parallelism / 2; i++)
        {
            tasks.Add(AcceptAsync(recipient.AccessToken, requestId));
            tasks.Add(RejectAsync(recipient.AccessToken, requestId));
            tasks.Add(CancelAsync(sender.AccessToken, requestId));
        }

        var responses = await Task.WhenAll(tasks);

        Assert.DoesNotContain(responses, r => (int)r.StatusCode >= 500);
        var accepted = responses.Count(r => r.StatusCode == HttpStatusCode.OK);
        var removed = responses.Count(r => r.StatusCode == HttpStatusCode.NoContent);
        Assert.Equal(1, accepted + removed);
        Assert.Equal(accepted, await CountFriendshipsBetweenAsync(sender.AccountId, recipient.AccountId));
        Assert.Equal(0, await CountFriendRequestsBetweenAsync(sender.AccountId, recipient.AccountId));
    }

    [Fact]
    public async Task RequestsInBothDirectionsAtTheSameTime_ExactlyOneCreated()
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        var anaCode = await CreateCodeAsync(ana.AccessToken);
        var betoCode = await CreateCodeAsync(beto.AccessToken);

        var responses = await Task.WhenAll(
            Enumerable.Range(0, Parallelism).Select(i => i % 2 == 0
                ? RedeemAsync(ana.AccessToken, betoCode)
                : RedeemAsync(beto.AccessToken, anaCode)));
        var bodies = await Task.WhenAll(responses.Select(r => r.Content.ReadAsStringAsync()));

        Assert.DoesNotContain(responses, r => (int)r.StatusCode >= 500);
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        for (var i = 0; i < responses.Length; i++)
        {
            if (responses[i].StatusCode == HttpStatusCode.Conflict)
            {
                Assert.Contains("request_already_pending", bodies[i]);
            }
        }

        Assert.Equal(1, await CountFriendRequestsBetweenAsync(ana.AccountId, beto.AccountId));
    }
}
