using Jellyfin.Plugin.TasiaGroups;
using Xunit;

namespace TasiaGroups.Tests;

public class TreeTests
{
    private static Group Make(Guid? parent = null, params Guid[] libraries) =>
        new(Guid.NewGuid(), parent, "AIO", "", "#006699", null, libraries, false, []);

    private static Layout Draft(params Group[] groups) => new(Guid.Empty, true, groups);

    [Fact]
    public void ParentRestrictionAppliesToChildrenEvenInReverseOrder()
    {
        var user = Guid.NewGuid();
        var library = Guid.NewGuid();
        var parent = Make() with { Restricted = true, Users = [user] };
        var child = Make(parent.Id, library);
        var layout = Draft(child, parent);
        Assert.Null(Tree.Check(layout));
        Assert.Empty(Tree.Visible(layout, Guid.NewGuid(), [library]));
        Assert.Empty(Tree.Visible(layout, user, []));
        Assert.Equal(2, Tree.Visible(layout, user, [library]).Length);
        Assert.Empty(Tree.Visible(layout with { Enabled = false }, user, [library]));
    }

    [Fact]
    public void PreservesOrderAndPrunesInaccessibleLibrariesAndEmptyBranches()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var first = Make(null, b, Guid.NewGuid(), a);
        var second = Make(null, Guid.NewGuid());
        var empty = Make();
        var hidden = Make(empty.Id, Guid.NewGuid()) with { Restricted = true };
        var tiles = Tree.Visible(Draft(first, empty, hidden, second), Guid.NewGuid(),
            [a, b, second.Libraries[0], hidden.Libraries[0]]);
        Assert.Equal(new[] { first.Id, second.Id }, tiles.Select(t => t.Id));
        Assert.Equal(new[] { b, a }, tiles[0].Libraries);
    }

    [Fact]
    public void RejectsCyclesAndMissingParents()
    {
        var root = Make();
        var child = Make(root.Id);
        Assert.NotNull(Tree.Check(Draft(child)));
        Assert.NotNull(Tree.Check(Draft(root with { ParentId = child.Id }, child)));
    }

    [Fact]
    public void RejectsDuplicatesAndInvalidAppearance()
    {
        var id = Guid.NewGuid();
        var root = Make(null, id);
        Assert.NotNull(Tree.Check(Draft(root, root)));
        Assert.NotNull(Tree.Check(Draft(root, Make(null, id))));
        Assert.NotNull(Tree.Check(Draft(root with { Cover = "https://example.org" })));
        Assert.NotNull(Tree.Check(Draft(root with { Color = "#123" })));
    }

    [Fact]
    public void DeepNestingDoesNotUseCallStack()
    {
        var groups = new List<Group> { Make() };
        for (int i = 1; i < 5000; i++) groups.Add(Make(groups[^1].Id));
        var library = Guid.NewGuid();
        groups.Add(Make(groups[^1].Id, library));
        groups.Reverse();
        var layout = Draft(groups.ToArray());
        Assert.Null(Tree.Check(layout));
        Assert.Equal(groups.Count, Tree.Visible(layout, Guid.NewGuid(), [library]).Length);
    }
}
