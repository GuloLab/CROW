using System.Collections.Concurrent;
using Crow.Shell;
using Xunit;

namespace Crow.Tests;

[Collection(typeof(TimedTests))]
public class OpenRequestsTests
{
    [Fact]
    public void Several_projects_reach_the_first_instance()
    {
        string name = $"CROW.Test.{Guid.NewGuid():N}";
        string[] paths = [@"C:\Schémas\été n° 1.crow", @"D:\b.crow", @"\\serveur\partage\c.crow"];
        using var got = new BlockingCollection<string>();
        OpenRequests.Listen(got.Add, name);
        Parallel.ForEach(paths, p => OpenRequests.Send(p, name));
        Assert.Equal(paths.Order(), Enumerable.Range(0, 3).Select(_ => got.TryTake(out var p, 5000) ? p : "rien reçu").Order());
    }
}
