using ElfReader.Elves;
using Workshop.Painting;

namespace Factory.Tests;

public class ElfTests
{
    [Fact]
    public async Task Offline_elf_finds_the_gift()
    {
        var elf = new OfflineElf();
        var o = await elf.ReadAsync("Drogi Mikołaju, chciałabym czerwony rower z dzwonkiem.", CancellationToken.None);
        Assert.Equal("Red bicycle with a bell", o.GiftTitle);
        Assert.True(o.NiceScore >= 0.4);
        Assert.Equal("pl", o.Language);
    }

    [Fact]
    public async Task Offline_elf_spots_naughty_letters()
    {
        var o = await new OfflineElf().ReadAsync("Santa, I want a sled NOW. My brother is stupid, punish him or else.", CancellationToken.None);
        Assert.True(o.NiceScore < 0.4);
    }

    [Fact]
    public void Image_prompt_uses_the_template()
    {
        var p = PromptTemplate.Build("a small red bicycle.");
        Assert.StartsWith("Product photograph of a single toy: a small red bicycle. Centered", p);
        Assert.Contains("#1F5B3A", p);
        Assert.DoesNotContain("{GIFT}", p);
    }
}
