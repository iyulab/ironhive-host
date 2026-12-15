using System.Text.Json;
using AwesomeAssertions;
using IronHive.Agent.Mode;
using IronHive.Host.Tools;
using Microsoft.Extensions.AI;

namespace IronHive.Host.Tests.Tools;

/// <summary>
/// Unit tests for <see cref="ResilientFunctionInvoker"/> — the model-actionable
/// recovery directive.
///
/// <para>
/// A short directive ("Retry the call with ALL required parameters specified") is too
/// .NET-jargon-flavoured for a small/quantized model to act on: such models keep retrying
/// with empty arguments and never reach a non-empty answer, even with strengthened tool
/// descriptions and system prompt. The directive is therefore procedural language that
/// names a recovery procedure and explicitly forbids the empty-args retry pattern.
/// </para>
/// </summary>
public class ResilientFunctionInvokerTests
{
    private const string MarshallerMissingPathMessage =
        "The arguments dictionary is missing a value for the required parameter 'path'.";

    /// <summary>
    /// The parameter name the M.E.AI marshaller stamps on its ArgumentException — a
    /// literal string, not a C# parameter reference. Hoisted to a const so CA1507's
    /// nameof refactor doesn't fire on every test that needs to reproduce the shape.
    /// </summary>
    private const string MarshallerParamName = "arguments";

    /// <summary>
    /// AIFunction whose body unconditionally throws the exception M.E.AI's reflection
    /// marshaller raises when a required key is missing from the arguments dictionary.
    /// Reproduces the exact failure mode <see cref="ResilientFunctionInvoker"/> rescues.
    /// </summary>
    private sealed class MissingPathFunction : AIFunction
    {
        public override string Name => "read_file";

        protected override ValueTask<object?> InvokeCoreAsync(
            AIFunctionArguments arguments,
            CancellationToken cancellationToken)
        {
            throw new ArgumentException(MarshallerMissingPathMessage, paramName: MarshallerParamName);
        }
    }

    private static FunctionInvocationContext ContextFor(AIFunction function) =>
        new()
        {
            Function = function,
            Arguments = new AIFunctionArguments()
        };

    private static async Task<string> InvokeAndGetDirectiveAsync(AIFunction function)
    {
        var invoker = ResilientFunctionInvoker.Create();
        var result = await invoker(ContextFor(function), CancellationToken.None);
        var refusal = result.Should().BeOfType<ToolCallRefusal>(
            because: "the tool did not run, so the call must not read as completed").Subject;
        refusal.Kind.Should().Be(ToolCallRefusalKind.InvalidArguments);
        return refusal.Message;
    }

    [Fact]
    public async Task MissingRequiredParameter_DirectiveNamesToolAndParameter()
    {
        var directive = await InvokeAndGetDirectiveAsync(new MissingPathFunction());

        directive.Should().Contain("read_file",
            because: "the model needs to know which tool the rejection refers to");
        directive.Should().Contain("'path'",
            because: "the missing parameter name must be quoted explicitly so the model can locate it in its schema");
    }

    [Fact]
    public async Task MissingRequiredParameter_DirectiveUsesProceduralRecoveryLanguage()
    {
        // Contract: directive must read as a procedure, not a stack-trace fragment.
        // Each clause below is load-bearing for small-model self-correction (a short
        // directive is insufficient on Gemma 4 E4B at gguf:default, even with
        // strengthened tool descriptions).
        var directive = await InvokeAndGetDirectiveAsync(new MissingPathFunction());

        directive.Should().Contain("rejected",
            because: "the model must understand the previous attempt did not run");
        directive.Should().Contain("Look at",
            because: "small models benefit from an explicit instruction to re-read the user's message for the parameter value");
        directive.Should().Contain("Do NOT",
            because: "the empty-args retry pattern must be forbidden in language the model can act on (uppercase NOT is a Gemma/Llama-family attention anchor)");
        directive.Should().Contain("empty",
            because: "the failure mode being prevented (empty arguments) must be named so the model can recognize it");
        directive.Should().Contain("different tool",
            because: "the model must be given an alternative escape hatch — pick another tool — so it does not have to retry the same one");
    }

    [Fact]
    public async Task MissingRequiredParameter_DirectiveDoesNotEchoNetJargon()
    {
        // Negative regression — the prior directive used phrasing like "Retry the call
        // with ALL required parameters specified" which empirically failed to drive
        // self-correction on small models. Make sure no rewrite accidentally restores it.
        var directive = await InvokeAndGetDirectiveAsync(new MissingPathFunction());

        directive.Should().NotContain("ALL required parameters specified",
            because: "the .NET-jargon phrasing does not drive self-correction on small models");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AValueThatDoesNotConvert_IsRefusedByName_AndTheToolDoesNotRun(bool asJson)
    {
        var ran = false;
        var fn = AIFunctionFactory.Create((int count) => { ran = true; return count; }, "repeat");
        var context = ContextFor(fn);
        context.Arguments["count"] = asJson ? JsonSerializer.SerializeToElement("ten") : "ten";

        var result = await ResilientFunctionInvoker.Create()(context, TestContext.Current.CancellationToken);

        var refusal = result.Should().BeOfType<ToolCallRefusal>().Subject;
        refusal.Kind.Should().Be(ToolCallRefusalKind.InvalidArguments);
        refusal.Message.Should().Contain("repeat").And.Contain("'count' (integer)");
        ran.Should().BeFalse();
    }

    [Fact]
    public async Task AJsonExceptionTheToolBodyThrows_IsTheToolsFailure_NotARefusal()
    {
        // The arguments bound and the tool ran: reading it as «not run» would invite the caller to run it again.
        var fn = AIFunctionFactory.Create((int count) => count > 0 ? throw new JsonException("settings.json is not valid JSON") : count, "load_settings");
        var context = ContextFor(fn);
        context.Arguments["count"] = 1;

        Func<Task> action = async () => await ResilientFunctionInvoker.Create()(context, CancellationToken.None);

        (await action.Should().ThrowAsync<JsonException>()).WithMessage("settings.json*");
    }

    [Fact]
    public async Task AnArgumentExceptionTheToolBodyThrowsAboutItsOwnArguments_IsTheToolsFailure()
    {
        // Same ParamName as the marshaller's, without its sentence: a body that checks a parameter it calls «arguments».
        var fn = new ThrowingFunction("run_command",
            new ArgumentException("invalid argument shape", paramName: MarshallerParamName));

        Func<Task> action = async () => await ResilientFunctionInvoker.Create()(ContextFor(fn), CancellationToken.None);

        await action.Should().ThrowAsync<ArgumentException>().Where(ex => ex.ParamName == MarshallerParamName);
    }

    [Fact]
    public async Task UnrelatedArgumentException_IsNotSwallowed()
    {
        // ResilientFunctionInvoker is scoped to ParamName=="arguments". Any other
        // ArgumentException must propagate so consumer code can observe genuine bugs.
        var fn = new ThrowingFunction("foo",
            new ArgumentException("not the marshaller", paramName: "somethingElse"));
        var invoker = ResilientFunctionInvoker.Create();

        Func<Task> action = async () => await invoker(ContextFor(fn), CancellationToken.None);

        await action.Should().ThrowAsync<ArgumentException>()
            .Where(ex => ex.ParamName == "somethingElse");
    }

    [Fact]
    public async Task MiddlewareForm_WhenTheRestOfThePipelineThrowsTheMarshallerError_ReturnsTheSameDirective()
    {
        var middleware = new ResilientArgumentsMiddleware();
        var fn = new MissingPathFunction();

        var result = await middleware.InvokeAsync(
            ContextFor(fn),
            (context, ct) => context.Function.InvokeAsync(context.Arguments, ct),
            CancellationToken.None);

        result!.ToString().Should().Be(await InvokeAndGetDirectiveAsync(fn),
            because: "the delegate and the middleware share one implementation");
    }

    [Fact]
    public async Task MiddlewareForm_PassesAResultThrough_AndLetsUnrelatedExceptionsPropagate()
    {
        var middleware = new ResilientArgumentsMiddleware();
        var context = ContextFor(new MissingPathFunction());

        var passed = await middleware.InvokeAsync(context, (_, _) => new ValueTask<object?>("tool output"), CancellationToken.None);
        passed.Should().Be("tool output");

        Func<Task> action = async () => await middleware.InvokeAsync(
            context,
            (_, _) => throw new InvalidOperationException("tool bug"),
            CancellationToken.None);
        await action.Should().ThrowAsync<InvalidOperationException>();
    }

    private sealed class ThrowingFunction : AIFunction
    {
        private readonly string _name;
        private readonly Exception _toThrow;

        public ThrowingFunction(string name, Exception toThrow)
        {
            _name = name;
            _toThrow = toThrow;
        }

        public override string Name => _name;

        protected override ValueTask<object?> InvokeCoreAsync(
            AIFunctionArguments arguments,
            CancellationToken cancellationToken)
        {
            throw _toThrow;
        }
    }
}
