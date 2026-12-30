using Odm.Modules.Software.Application;

namespace Odm.Tests;

public class DependencyRulesTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid(), D = Guid.NewGuid();

    private static ILookup<Guid, Guid> Edges(params (Guid From, Guid To)[] edges) =>
        edges.ToLookup(e => e.From, e => e.To);

    [Fact]
    public void Closure_contains_indirect_dependencies()
    {
        var closure = DependencyRules.Closure(A, Edges((A, B), (B, C)));
        Assert.Equal(2, closure.Count);
        Assert.Contains(B, closure);
        Assert.Contains(C, closure);
        Assert.DoesNotContain(A, closure);
    }

    [Fact]
    public void Closure_survives_cycles()
    {
        var closure = DependencyRules.Closure(A, Edges((A, B), (B, A)));
        Assert.Equal([B], closure.ToArray());
    }

    [Fact]
    public void Self_dependency_is_rejected() =>
        Assert.NotNull(DependencyRules.Validate(A, [A], new HashSet<Guid> { A }, Edges()));

    [Fact]
    public void Unknown_package_is_rejected() =>
        Assert.NotNull(DependencyRules.Validate(A, [B], new HashSet<Guid> { A }, Edges()));

    [Fact]
    public void Cycle_is_rejected()
    {
        // B already needs A: A must not need B.
        var error = DependencyRules.Validate(A, [B], new HashSet<Guid> { A, B }, Edges((B, A)));
        Assert.NotNull(error);
    }

    [Fact]
    public void Indirect_cycle_is_rejected()
    {
        var error = DependencyRules.Validate(A, [B], new HashSet<Guid> { A, B, C }, Edges((B, C), (C, A)));
        Assert.NotNull(error);
    }

    [Fact]
    public void Valid_dependencies_are_accepted() =>
        Assert.Null(DependencyRules.Validate(A, [B, C], new HashSet<Guid> { A, B, C, D }, Edges((B, D))));

    [Fact]
    public void Too_deep_nesting_is_rejected()
    {
        var chain = Enumerable.Range(0, 12).Select(_ => Guid.NewGuid()).ToList();
        var edges = Edges(chain.Zip(chain.Skip(1), (a, b) => (a, b)).ToArray());
        var all = chain.Append(A).ToHashSet();
        Assert.NotNull(DependencyRules.Validate(A, [chain[0]], all, edges));
    }

    [Fact]
    public void Needed_by_lists_direct_dependents_on_the_device()
    {
        // A needs B, B needs C; D needs C but is not on the device.
        var edges = Edges((A, B), (B, C), (D, C));

        Assert.Equal([B], DependencyRules.NeededBy(C, [A, B, C], edges).ToArray());
        Assert.Empty(DependencyRules.NeededBy(A, [A, B, C], edges));
    }

    [Fact]
    public void Skipped_dependencies_are_reported_with_their_reason()
    {
        var edges = Edges((A, B), (A, C), (C, D));

        // B: other platform, C: on the device, D (indirect): no version.
        var skipped = DependencyRules.Skipped(A, edges, new HashSet<Guid> { A, C }, id => id != B, new HashSet<Guid> { A, B, C });

        Assert.Equal(2, skipped.Count);
        Assert.Contains((B, "platform"), skipped);
        Assert.Contains((D, "noVersion"), skipped);
    }

    [Fact]
    public void Dependency_that_is_only_not_created_yet_is_not_reported() =>
        Assert.Empty(DependencyRules.Skipped(A, Edges((A, B)), new HashSet<Guid> { A }, _ => true, new HashSet<Guid> { A, B }));
}
