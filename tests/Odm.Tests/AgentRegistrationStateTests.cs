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
