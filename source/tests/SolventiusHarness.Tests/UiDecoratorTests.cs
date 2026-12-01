using System.Reflection;

using SolventiusHarness.Herdr;
using SolventiusHarness.Logger;
using SolventiusHarness.UI;

namespace SolventiusHarness.Tests;

public class UiDecoratorTests
{
    public static List<string> NotForwarded(Type decorator)
    {
        InterfaceMapping map = decorator.GetInterfaceMap(typeof(IUserInterface));
        return [.. map.InterfaceMethods
            .Where((_, i) => map.TargetMethods[i].DeclaringType != decorator)
            .Select(m => m.Name)];
    }

    [Theory]
    [InlineData(typeof(NotifyUi))]
    [InlineData(typeof(TranscriptUi))]
    [InlineData(typeof(HerdrUi))]
    [InlineData(typeof(HeadlessUi))]
    public void Decorator_forwards_every_interface_member(Type decorator)
    {
        Assert.Empty(NotForwarded(decorator));
    }

    [Fact]
    public void Interface_has_default_members_a_decorator_can_forget()
    {
        string[] defaults = [.. typeof(IUserInterface).GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(m => !m.IsAbstract).Select(m => m.Name)];

        Assert.Contains("get_CanWake", defaults);
        Assert.Contains("StartTurn", defaults);
    }
}
