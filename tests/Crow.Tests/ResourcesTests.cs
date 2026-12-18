using Crow.Resources;
using Xunit;

namespace Crow.Tests;

public class ResourcesTests
{
    [Fact]
    public void AppName_is_read_from_resources() => Assert.Equal("CROW", Strings.AppName);
}
