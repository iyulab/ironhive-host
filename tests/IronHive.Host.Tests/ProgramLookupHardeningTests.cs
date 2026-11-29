using IronHive.Cli.Infrastructure;
using Xunit;

namespace IronHive.Host.Tests;

/// <summary>
/// The CLI is an application, so on Windows it sets for itself the variable that makes a program named without a folder
/// come from PATH only; a library would not.
/// </summary>
public sealed class ProgramLookupHardeningTests
{
    private static (Dictionary<string, string?> Env, Func<string, string?> Get, Action<string, string?> Set) Fake(string? initial = null)
    {
        var env = new Dictionary<string, string?>();
        if (initial is not null)
        {
            env[ProgramLookupHardening.Variable] = initial;
        }

        return (env, name => env.GetValueOrDefault(name), (name, value) => env[name] = value);
    }

    [Fact]
    public void On_Windows_the_variable_is_set_for_the_process()
    {
        var (env, get, set) = Fake();

        ProgramLookupHardening.Apply(windows: true, get, set);

        Assert.Equal("1", env[ProgramLookupHardening.Variable]);
    }

    [Fact]
    public void A_value_the_user_already_set_is_left_alone()
    {
        var (env, get, set) = Fake("0");

        ProgramLookupHardening.Apply(windows: true, get, set);

        Assert.Equal("0", env[ProgramLookupHardening.Variable]);
    }

    [Fact]
    public void Elsewhere_nothing_is_set()
    {
        var (env, get, set) = Fake();

        ProgramLookupHardening.Apply(windows: false, get, set);

        Assert.Empty(env);
    }
}
