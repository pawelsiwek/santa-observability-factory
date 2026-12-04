using Factory.Shared.Api;
using Factory.Shared.Domain;

namespace Factory.Tests;

public class ValidationTests
{
    private static CreateLetterRequest Req(string? text = "Dear Santa, a sled please.", string? name = "Zosia", string? country = "PL") =>
        new(text, name, country, true, null);

    [Fact]
    public void A_normal_letter_passes()
    {
        var r = LetterValidation.Validate(Req());
        Assert.True(r.Ok);
        Assert.Equal("PL", r.Country);
        Assert.Equal("Zosia", r.Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Empty_letter_is_rejected(string? text) => Assert.Contains("letterText", LetterValidation.Validate(Req(text)).Errors.Keys);

    [Fact]
    public void Letters_over_1000_chars_are_rejected()
    {
        Assert.True(LetterValidation.Validate(Req(new string('a', 1000))).Ok);
        Assert.Contains("letterText", LetterValidation.Validate(Req(new string('a', 1001))).Errors.Keys);
    }

    [Fact]
    public void Only_the_first_name_is_kept() => Assert.Equal("Zosia", LetterValidation.Validate(Req(name: "Zosia Kowalska")).Name);

    [Fact]
    public void Name_is_optional() => Assert.Null(LetterValidation.Validate(Req(name: " ")).Name);

    [Theory]
    [InlineData("<script>")]
    [InlineData("abcdefghijklmnopqrstuvwxyzabcdefgh")]
    public void Odd_names_are_rejected(string name) => Assert.Contains("childName", LetterValidation.Validate(Req(name: name)).Errors.Keys);

    [Theory]
    [InlineData("ZZ")]
    [InlineData(null)]
    public void Unknown_country_is_rejected(string? c) => Assert.Contains("country", LetterValidation.Validate(Req(country: c)).Errors.Keys);

    [Fact]
    public void Somewhere_else_is_a_country() => Assert.True(LetterValidation.Validate(Req(country: "xx")).Ok);
}
