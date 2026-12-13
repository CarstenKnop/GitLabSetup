using Xunit;

namespace Demo.Greeter.Tests;

public class GreetingTests
{
    [Fact]
    public void A_name_is_greeted()
    {
        Assert.Equal("Hello, Ada!", Greeting.For("Ada"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Without_a_name_the_greeting_is_still_polite(string? name)
    {
        Assert.Equal("Hello, there!", Greeting.For(name));
    }

    [Fact]
    public void Spaces_around_a_name_are_left_out()
    {
        Assert.Equal("Hello, Grace!", Greeting.For("  Grace "));
    }

    [Fact]
    public void The_library_says_where_the_greeting_comes_from()
    {
        Assert.StartsWith("This greeting comes from the library Demo.Greeter ", Greeting.Source);
        Assert.NotEqual("unknown", Greeting.Version);
    }
}
