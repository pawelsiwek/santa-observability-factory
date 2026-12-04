using Factory.Shared.Domain;

namespace Factory.Tests;

public class StateMachineTests
{
    [Theory]
    [InlineData("received", "read")]
    [InlineData("read", "painted")]
    [InlineData("read", "coal")]
    [InlineData("painted", "packed")]
    [InlineData("coal", "packed")]
    [InlineData("packed", "shipped")]
    [InlineData("shipped", "delivered")]
    public void Forward_steps_are_allowed(string from, string to) => Assert.True(LetterStatus.CanTransition(from, to));

    [Theory]
    [InlineData("read", "received")]       // backwards
    [InlineData("received", "painted")]    // skip
    [InlineData("painted", "coal")]        // sideways
    [InlineData("delivered", "delivered")] // self
    [InlineData("received", "waiting_budget")] // event, not a status
    [InlineData("received", "defect")]
    [InlineData("bogus", "read")]
    public void Other_steps_are_rejected(string from, string to) => Assert.False(LetterStatus.CanTransition(from, to));

    [Fact]
    public void Packed_has_two_predecessors() => Assert.Equal(["coal", "painted"], LetterStatus.PredecessorsOf("packed").Order());

    [Theory]
    [InlineData("read", "read", true)]
    [InlineData("painted", "read", true)]
    [InlineData("coal", "painted", true)]
    [InlineData("received", "read", false)]
    public void Redelivery_is_a_noop_once_target_reached(string current, string target, bool expected) =>
        Assert.Equal(expected, LetterStatus.AtOrBeyond(current, target));
}
