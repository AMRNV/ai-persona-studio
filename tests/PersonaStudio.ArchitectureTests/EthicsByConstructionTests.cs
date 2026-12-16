using System.Reflection;
using System.Runtime.CompilerServices;
using NetArchTest.Rules;
using PersonaStudio.Application.Abstractions;
using PersonaStudio.Domain.Fans;
using PersonaStudio.Safety.Policy;

namespace PersonaStudio.ArchitectureTests;

/// <summary>
/// ADR-0008: the guarantees that make the engine hard to turn predatory. If one of these fails,
/// someone is removing a safety rail — that needs a design discussion, not a test edit.
/// </summary>
public class EthicsByConstructionTests
{
    private static readonly Assembly Domain = typeof(Person).Assembly;
    private static readonly Assembly Safety = typeof(WellbeingPolicyEngine).Assembly;
    private static readonly Assembly Application = typeof(IPlatformAdapter).Assembly;
    private static readonly Assembly Infrastructure = typeof(Infrastructure.DependencyInjection).Assembly;

    [Fact]
    public void PolicyCleared_is_sealed_and_cannot_be_constructed_outside_Safety()
    {
        var type = typeof(PolicyCleared<>);
        Assert.True(type.IsSealed);
        Assert.Empty(type.GetConstructors(BindingFlags.Public | BindingFlags.Instance));
        Assert.All(type.GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance), c => Assert.True(c.IsAssembly));
    }

    [Fact]
    public void PolicyDecision_factories_are_internal()
    {
        var methods = typeof(PolicyDecision<>).GetMethods(BindingFlags.Public | BindingFlags.Static);
        Assert.DoesNotContain(methods, m => m.Name is "Allow" or "Refuse");
        Assert.Empty(typeof(PolicyDecision<>).GetConstructors(BindingFlags.Public | BindingFlags.Instance));
    }

    [Fact]
    public void Every_platform_send_method_requires_a_cleared_value()
    {
        var methods = typeof(IPlatformAdapter).GetMethods().Where(m => m.ReturnType == typeof(Task<PlatformSendResult>)).ToList();
        Assert.NotEmpty(methods);
        Assert.All(methods, m => Assert.Contains(
            m.GetParameters(),
            p => p.ParameterType.IsGenericType && p.ParameterType.GetGenericTypeDefinition() == typeof(PolicyCleared<>)));
    }

    [Fact]
    public void Wellbeing_policy_cannot_be_swapped_through_an_interface_or_subclass()
    {
        Assert.True(typeof(WellbeingPolicyEngine).IsSealed);
        Assert.Empty(typeof(WellbeingPolicyEngine).GetInterfaces());
        var all = new[] { Domain, Safety, Application, Infrastructure }.SelectMany(a => a.GetTypes());
        Assert.DoesNotContain(all, t => t.IsInterface && t.Name.Contains("Wellbeing", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Safety_exposes_internals_only_to_its_tests()
    {
        var friends = Safety.GetCustomAttributes<InternalsVisibleToAttribute>().Select(a => a.AssemblyName).ToList();
        Assert.Equal(["PersonaStudio.Safety.Tests"], friends);
    }

    [Fact]
    public void Only_Safety_can_change_fan_standing()
    {
        var friends = Domain.GetCustomAttributes<InternalsVisibleToAttribute>().Select(a => a.AssemblyName).Order().ToList();
        Assert.Equal(["PersonaStudio.Domain.Tests", "PersonaStudio.Safety"], friends);

        string[] guarded =
        [
            nameof(Person.Standing), nameof(Person.StandingLockedUntil), nameof(Person.NewFanCapsUntil),
            nameof(Person.SelfLimitCad), nameof(Person.SelfLimitRaiseAllowedAt), nameof(Person.GraduatedAt),
        ];
        foreach (var name in guarded)
        {
            var setter = typeof(Person).GetProperty(name)!.SetMethod!;
            Assert.False(setter.IsPublic, $"{name} must not have a public setter.");
        }
    }

    [Fact]
    public void Safety_limits_are_compile_time_constants()
    {
        var fields = typeof(SafetyLimits).GetFields(BindingFlags.Public | BindingFlags.Static);
        Assert.NotEmpty(fields);
        // C# emits "const decimal" as static readonly + [DecimalConstant]; both are fixed at compile time.
        Assert.All(fields, f => Assert.True(
            f.IsLiteral || (f.IsInitOnly && f.GetCustomAttribute<DecimalConstantAttribute>() is not null),
            $"{f.Name} must be const."));
    }
}

public class LayeringTests
{
    [Fact]
    public void Domain_depends_on_nothing_in_the_solution() =>
        AssertNoDependency(typeof(Person).Assembly, "PersonaStudio.Safety", "PersonaStudio.Application", "PersonaStudio.Infrastructure", "PersonaStudio.Web", "Microsoft.EntityFrameworkCore");

    [Fact]
    public void Safety_depends_only_on_Domain() =>
        AssertNoDependency(typeof(WellbeingPolicyEngine).Assembly, "PersonaStudio.Application", "PersonaStudio.Infrastructure", "PersonaStudio.Web", "Microsoft.EntityFrameworkCore", "System.Net.Http");

    [Fact]
    public void Application_does_not_depend_on_Infrastructure() =>
        AssertNoDependency(typeof(IPlatformAdapter).Assembly, "PersonaStudio.Infrastructure", "PersonaStudio.Web", "Microsoft.EntityFrameworkCore");

    private static void AssertNoDependency(Assembly assembly, params string[] forbidden)
    {
        var result = Types.InAssembly(assembly).ShouldNot().HaveDependencyOnAny(forbidden).GetResult();
        Assert.True(result.IsSuccessful, "Offending types: " + string.Join(", ", result.FailingTypeNames ?? []));
    }
}
