using System.Reflection;
using Odm.Modules.Agents.Domain;
using Odm.SharedKernel.Contracts;

namespace Odm.Tests;

public class JobTypeTests
{
    [Fact]
    public void Every_shared_job_type_can_be_queued()
    {
        var shared = typeof(AgentJobTypes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral)
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

        Assert.NotEmpty(shared);
        Assert.All(shared, type => Assert.Contains(type, JobTypes.All));
    }
}
