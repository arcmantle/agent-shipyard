using System.Reflection;

namespace AgentLogbook.Cli.FakeHost;

/// <summary>
/// A store interface that answers only the calls that a test scripted. Any other call throws, so a handler that reaches past the data of
/// the test fails it. Every call is recorded with its arguments.
/// </summary>
/// <typeparam name="TStore">The store interface.</typeparam>
public class ScriptedStore<TStore> : DispatchProxy
	where TStore : class
{
	private readonly Dictionary<string, Func<object?[], Task<object?>>> answers = [];
	private readonly List<(string Method, object?[] Arguments)> calls = [];

	/// <summary>The arguments of every call to <paramref name="method"/>, in call order, without the cancellation token.</summary>
	public IReadOnlyList<object?[]> CallsOf(string method)
	{
		lock (calls)
		{
			return [.. calls.Where(call => call.Method == method).Select(call => call.Arguments)];
		}
	}

	/// <summary>Answers each call to <paramref name="method"/> with the value that <paramref name="answer"/> returns for its arguments. It may throw.</summary>
	public ScriptedStore<TStore> On(string method, Func<object?[], object?> answer)
	{
		answers[method] = arguments => Task.FromResult(answer(arguments));
		return this;
	}

	/// <summary>Answers each call to <paramref name="method"/> with the same value.</summary>
	public ScriptedStore<TStore> Returns(string method, object? result) => On(method, _ => result);

	/// <summary>Answers a call to <paramref name="method"/> after <paramref name="answer"/> completes. A test uses it to keep a request active.</summary>
	public ScriptedStore<TStore> OnAsync(string method, Func<object?[], Task<object?>> answer)
	{
		answers[method] = answer;
		return this;
	}

	protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
	{
		ArgumentNullException.ThrowIfNull(targetMethod);
		var arguments = (args ?? []).Where(argument => argument is not CancellationToken).ToArray();
		lock (calls)
		{
			calls.Add((targetMethod.Name, arguments));
		}

		if (!answers.TryGetValue(targetMethod.Name, out var answer))
		{
			throw new InvalidOperationException($"{typeof(TStore).Name}.{targetMethod.Name} is not part of this test.");
		}

		var pending = answer(arguments);
		var returnType = targetMethod.ReturnType;
		if (returnType == typeof(Task))
		{
			return Complete(pending);
		}

		var resultType = returnType.GetGenericArguments()[0];
		return typeof(ScriptedStore<TStore>).GetMethod(nameof(Convert), BindingFlags.NonPublic | BindingFlags.Static)!
			.MakeGenericMethod(resultType)
			.Invoke(null, [pending]);
	}

	private static async Task Complete(Task<object?> pending) => _ = await pending;

	private static async Task<TResult> Convert<TResult>(Task<object?> pending) => (TResult)(await pending)!;
}

/// <summary>Creates scripted stores.</summary>
public static class ScriptedStore
{
	/// <summary>Creates the store that handlers call, and the script that answers for it.</summary>
	public static (TStore Store, ScriptedStore<TStore> Script) Create<TStore>()
		where TStore : class
	{
		var store = DispatchProxy.Create<TStore, ScriptedStore<TStore>>();
		return (store, (ScriptedStore<TStore>)(object)store);
	}
}
