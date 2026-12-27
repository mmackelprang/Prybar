using FluentAssertions;
using Prybar.Core.Models;

namespace Prybar.Native.Tests;

public sealed class EngineNamesTests
{
    [Theory]
    [InlineData("FUN_00401000", true)]
    [InlineData("_FUN_00401000", true)]
    [InlineData("__sub_401000", true)]
    [InlineData("Panel::_FUN_00401000", true)]
    [InlineData("switchD_00401a2b::caseD_1", true)]
    [InlineData("switchD_00401a2b::switchD", true)]
    [InlineData("switchD_00401a2b::default", true)]
    [InlineData("caseD_1", true)]
    [InlineData("_FUN_00402000", false)] // The address of another function.
    [InlineData("_sub_add", false)]
    [InlineData("my_FUN_00401000", false)]
    [InlineData("switchD_Panel::caseD_open", false)]
    [InlineData("Panel::Send", false)]
    public void Name_from_an_address_is_made_up(string name, bool isMadeUp)
    {
        EngineNames.IsMadeUp(name, "0x00401000").Should().Be(isMadeUp);
        EngineNames.IsMadeUp(new NativeFunction { Name = name, EntryAddress = "0x00401000" }).Should().Be(isMadeUp);
    }

    [Fact]
    public void Class_can_show_that_the_name_is_made_up() =>
        EngineNames.IsMadeUp(new NativeFunction { Name = "default", FullName = "switchD_00401a2b::default", EntryAddress = "0x00401a40" }).Should().BeTrue();
}
