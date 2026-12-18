using Microsoft.Extensions.Options;
using Odm.Agent;

namespace Odm.Tests;

public class AgentRegistrationStateTests
{
    [Fact]
    public async Task Deleting_the_registration_forgets_credentials_and_certificate()
    {
        var directory = Path.Combine(Path.GetTempPath(), "odm-agent-state-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new AgentStateStore(Options.Create(new AgentOptions { StateDirectory = directory }));
            await store.SaveAsync(new AgentState(Guid.NewGuid(), "secret", Guid.NewGuid()), CancellationToken.None);
            await File.WriteAllTextAsync(Path.Combine(directory, "agent.key"), "key");
            await File.WriteAllTextAsync(Path.Combine(directory, "agent.crt"), "cert");
            await File.WriteAllTextAsync(Path.Combine(directory, "agent.json"), "{}");

            store.DeleteRegistration();

            Assert.Null(await store.LoadAsync(CancellationToken.None));
            Assert.False(File.Exists(Path.Combine(directory, "agent.key")));
            Assert.False(File.Exists(Path.Combine(directory, "agent.crt")));
            Assert.True(File.Exists(Path.Combine(directory, "agent.json"))); // configuration (server URL, token) stays

            store.DeleteRegistration(); // nothing left: no error
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

public class UnknownAgentResponseTests
{
    private static HttpResponseMessage Response(System.Net.HttpStatusCode status, string? marker)
    {
        var response = new HttpResponseMessage(status);
        if (marker is not null)
        {
            response.Headers.Add(ServerClient.UnknownAgentHeader, marker);
        }

        return response;
    }

    [Fact]
    public void Only_a_marked_401_means_the_agent_is_gone()
    {
        Assert.True(ServerClient.IsUnknownAgent(Response(System.Net.HttpStatusCode.Unauthorized, "unknown")));

        // A 401 from a reverse proxy, for a wrong secret or a missing certificate carries no marker.
        Assert.False(ServerClient.IsUnknownAgent(Response(System.Net.HttpStatusCode.Unauthorized, null)));
        Assert.False(ServerClient.IsUnknownAgent(Response(System.Net.HttpStatusCode.Unauthorized, "something")));
        Assert.False(ServerClient.IsUnknownAgent(Response(System.Net.HttpStatusCode.Forbidden, "unknown")));
    }

    [Fact]
    public void Agent_and_server_use_the_same_header()
    {
        Assert.Equal(Odm.Modules.Agents.Infrastructure.AgentAuthenticationHandler.StatusHeader, ServerClient.UnknownAgentHeader);
        Assert.Equal(Odm.Modules.Agents.Infrastructure.AgentAuthenticationHandler.StatusUnknown, "unknown");
    }
}
